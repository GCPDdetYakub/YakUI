using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YakUI.App.Resources;
using YakUI.App.Services;
using YakUI.Core.Catalog;
using YakUI.Core.Compat;
using YakUI.Core.Targets;

namespace YakUI.App.ViewModels;

public sealed record SortOption(CatalogSort Sort, string Title, bool DefaultDescending)
{
    /// <summary>Четыре сортировки каталога и «Установленных» (FR-26); первая — по умолчанию.</summary>
    public static IReadOnlyList<SortOption> All() =>
    [
        new(CatalogSort.Name, Strings.Cat_SortName, false),
        new(CatalogSort.Created, Strings.Cat_SortCreated, true),
        new(CatalogSort.Updated, Strings.Cat_SortUpdated, true),
        new(CatalogSort.FavoritesFirst, Strings.Cat_SortFavorites, false),
    ];
}

/// <summary>Данные для экрана «Каталог»: снимок кэша, установленные версии, приоритет краулера.</summary>
public interface ICatalogSource
{
    CatalogSnapshot LoadSnapshot();

    /// <summary>0.4.19 (FR-32a): итоги проверки по файлу; null — только метки.</summary>
    YakUI.Core.Archive.FileCompat? Files => null;

    IReadOnlyDictionary<string, string> InstalledFor(TargetChoice? choice);

    void Prioritize(IEnumerable<string> names);
}

/// <summary>
/// Экран «Каталог» (8, FR-21…FR-27): поиск, фильтры совместимости по выбранной цели, Mac-only, prerelease,
/// «установленные», «есть обновление», сортировки. Запрос выполняется в фоне; поиск — с задержкой 250 мс.
/// Пакеты «уточняется» из результата поднимаются в начало очереди краулера.
/// </summary>
public sealed partial class CatalogViewModel : ScreenViewModel
{
    private static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(250);

    private readonly ICatalogSource _source;
    private readonly TargetSelectorViewModel _target;
    private readonly IUiDispatcher _ui;
    private readonly IIconProvider _icons;
    private CatalogSnapshot _snapshot = CatalogSnapshot.Empty;
    private CancellationTokenSource? _pending;
    private int _version;

    public CatalogViewModel(ICatalogSource source, IPackageCardSource cardSource, TargetSelectorViewModel target, IUiDispatcher ui, IIconProvider? icons = null,
        FavoritesService? favorites = null, InstallProgressTracker? progress = null)
        : base(ScreenKind.Catalog, Strings.Nav_Catalog)
    {
        _progress = progress ?? new InstallProgressTracker(ui);
        Favorites = favorites;
        _source = source;
        _icons = icons ?? new PlaceholderIconProvider();
        _target = target;
        _ui = ui;
        Card = new PackageCardViewModel(cardSource, ui) { Favorites = favorites, ProgressTracker = _progress };
        Card.FileChecked += () => Refresh(immediate: true); // FR-32a: плитка — с итогом проверки
        if (favorites is not null)
            favorites.Changed += PostFavoriteChanged;

        SortOptions = SortOption.All();
        _selectedSort = SortOptions[0];

        _target.PropertyChanged += OnTargetChanged;
        SetRhinoMajors([6, 7, 8, 9]);
        // Установленные Rhino находятся после создания окна — пометка WIP пересчитывается.
        _target.Items.CollectionChanged += (_, _) => UpdateWip();
    }

    private void PostFavoriteChanged(string name) => _ui.Post(() => OnFavoriteChanged(name));

    /// <summary>0.4.17: окно пересоздано — отписаться от общих сервисов, запросы карточки отменить.</summary>
    public void Detach()
    {
        if (Favorites is { } f)
            f.Changed -= PostFavoriteChanged;
        _pending?.Cancel();
        Card.Detach();
    }

    /// <summary>0.4.15 (FR-22): группа «Rhino» — галочки по номерам версий из настроек (FR-81b).</summary>
    public ObservableCollection<RhinoFilterCheck> RhinoChecks { get; } = [];

    /// <summary>
    /// Номера версий из настроек. «WIP» — у версии новее всех установленных, если она сама не установлена как релиз.
    /// Отмеченные галочки сохраняются по номеру.
    /// </summary>
    private void UpdateWip()
    {
        var installed = _target.Items.Select(i => i.Choice?.Target?.Major).OfType<int>().ToList();
        var top = installed.Count == 0 ? int.MaxValue : installed.Max();
        foreach (var c in RhinoChecks)
            c.IsWip = c.Major > top;
    }

    public void SetRhinoMajors(IEnumerable<int> majors)
    {
        var on = RhinoChecks.Where(c => c.IsChecked).Select(c => c.Major).ToHashSet();
        var installed = _target.Items.Select(i => i.Choice?.Target?.Major).OfType<int>().ToList();
        var top = installed.Count == 0 ? int.MaxValue : installed.Max();
        RhinoChecks.Clear();
        foreach (var m in majors.Distinct().Order())
        {
            var check = new RhinoFilterCheck(m, m > top, on.Contains(m));
            check.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(RhinoFilterCheck.IsChecked))
                    return;
                FiltersChanged();
                Refresh(immediate: true);
            };
            RhinoChecks.Add(check);
        }
    }

    public IReadOnlyList<SortOption> SortOptions { get; }

    /// <summary>«Обновить каталог» (FR-21a, F5) — задаёт главное окно; null — в тестах без строки состояния.</summary>
    public System.Windows.Input.ICommand? RefreshCatalog { get; set; }

    /// <summary>Текущий снимок каталога (для дат версий на других экранах).</summary>
    public CatalogSnapshot Snapshot => _snapshot;

    /// <summary>Карточка выбранного пакета (FR-30).</summary>
    public PackageCardViewModel Card { get; }

    /// <summary>Крупный счётчик над каталогом (FR-110e): сколько пакетов показано сейчас — с фильтрами и поиском.</summary>
    [ObservableProperty]
    private string _shownCount = "0";

    private int _totalPackages;

    /// <summary>Подпись счётчика: «ПАКЕТОВ ДЛЯ RHINO 8.36 · ИЗ 1351»; для «Любой версии» — без номера Rhino.</summary>
    public string CounterCaption => _target.CurrentRelease is { } r
        ? string.Format(CultureInfo.CurrentCulture, Strings.Cat_Counter, string.Create(CultureInfo.InvariantCulture, $"{r.Major}.{r.Minor}"), _totalPackages)
        : string.Format(CultureInfo.CurrentCulture, Strings.Cat_CounterAny, _totalPackages);

    private readonly InstallProgressTracker _progress;

    /// <summary>Избранное (FR-22b); null — в тестах без сервиса.</summary>
    public FavoritesService? Favorites { get; }

    [ObservableProperty]
    private bool _onlyFavorites;

    partial void OnOnlyFavoritesChanged(bool value)
    {
        FiltersChanged();
        Refresh(immediate: true);
    }

    [RelayCommand]
    private void ToggleFavorite(CatalogItemViewModel? item)
    {
        if (item is not null)
            Favorites?.Toggle(item.Name);
    }

    private void OnFavoriteChanged(string name)
    {
        var on = Favorites?.Contains(name) == true;
        foreach (var i in Items.Where(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)))
            i.IsFavorite = on;
        Card.RefreshFavorite();
        if (OnlyFavorites || SelectedSort.Sort == CatalogSort.FavoritesFirst)
            Refresh(immediate: true);
    }

    public const double DefaultCardWidth = 440;
    public const double MinCardWidth = 320;
    public const double MaxCardWidth = 900;

    public static double ClampCardWidth(double width) =>
        double.IsFinite(width) && width > 0 ? Math.Clamp(Math.Round(width), MinCardWidth, MaxCardWidth) : DefaultCardWidth;

    /// <summary>Ширина карточки (разделитель между списком и карточкой); изменение сохраняется в настройках.</summary>
    [ObservableProperty]
    private double _cardWidth = DefaultCardWidth;

    [ObservableProperty]
    private string _searchText = "";

    [ObservableProperty]
    private SortOption _selectedSort;

    [ObservableProperty]
    private bool _descending;

    [ObservableProperty]
    private bool _showWindows;

    [ObservableProperty]
    private bool _showMac;

    [ObservableProperty]
    private bool _hidePrerelease;

    [ObservableProperty]
    private bool _onlyInstalled;

    [ObservableProperty]
    private bool _onlyWithUpdate;

    [ObservableProperty]
    private ObservableCollection<CatalogItemViewModel> _items = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private CatalogItemViewModel? _selectedItem;

    [ObservableProperty]
    private string _countText = "";

    [ObservableProperty]
    private bool _isEmpty;

    [ObservableProperty]
    private bool _isCacheEmpty = true;

    public bool HasSelection => SelectedItem is not null;

    /// <summary>Фильтр совместимости выключен («Любая версия», FR-81d): переключатели статусов неактивны.</summary>
    public bool IsCompatibilityFilterOn => _target.CurrentRelease is not null;

    /// <summary>Перечитать снимок кэша (при запуске, после построения кэша краулером) и обновить список.</summary>
    public Task ReloadAsync() => Task.Run(() =>
    {
        var snapshot = _source.LoadSnapshot();
        _ui.Post(() =>
        {
            _snapshot = snapshot;
            IsCacheEmpty = snapshot.Packages.Count == 0;
            Refresh(immediate: true);
        });
    });

    private string? _selectAfterRefresh;

    /// <summary>Показать пакет: поиск по имени и выбор строки (FR-58 «показать в каталоге»).</summary>
    public void ShowPackage(string name)
    {
        _selectAfterRefresh = name;
        if (SearchText == name)
            Refresh(immediate: true);
        else
            SearchText = name;
    }

    /// <summary>Текущий фильтр по состоянию переключателей и выбранной цели.</summary>
    public CatalogFilter BuildFilter()
    {
        // 0.4.15 (FR-22): группа «Совместимость» заменена группой «Rhino» — по статусам больше не фильтруется.
        var statuses = new HashSet<CompatibilityStatus>();

        var platforms = new HashSet<CatalogPlatform>();
        if (ShowWindows)
            platforms.Add(CatalogPlatform.Windows);
        if (ShowMac)
            platforms.Add(CatalogPlatform.Mac);

        return new CatalogFilter
        {
            Text = SearchText,
            Target = _target.CurrentRelease,
            Files = _source.Files,
            Statuses = statuses,
            Platforms = platforms,
            HidePrerelease = HidePrerelease,
            RhinoMajors = RhinoChecks.Where(c => c.IsChecked).Select(c => c.Major).ToHashSet(),
            OnlyInstalled = OnlyInstalled,
            Favorites = Favorites?.Snapshot(),
            OnlyFavorites = OnlyFavorites,
            OnlyWithUpdate = OnlyWithUpdate,
            Sort = SelectedSort.Sort,
            Descending = Descending,
        };
    }

    /// <summary>Последний запущенный запрос (для тестов).</summary>
    internal Task LastRefresh { get; private set; } = Task.CompletedTask;

    /// <summary>Запуск запроса; без <paramref name="immediate"/> — с задержкой (набор текста).</summary>
    internal void Refresh(bool immediate)
    {
        if (_suppressRefresh)
            return;
        if (ShowOnlyMarked)
        {
            // «Показать отмеченные» — все галочки, поверх поиска и фильтров (FR-110g, п. 7).
            _pending?.Cancel();
            ++_version;
            var marked = new ObservableCollection<CatalogItemViewModel>(Marked);
            var keep = SelectedItem?.Name;
            Items = marked;
            SelectedItem = keep is null ? null : marked.FirstOrDefault(i => string.Equals(i.Name, keep, StringComparison.OrdinalIgnoreCase));
            IsEmpty = marked.Count == 0;
            ShownCount = marked.Count.ToString(CultureInfo.CurrentCulture);
            LastRefresh = Task.CompletedTask;
            return;
        }

        _pending?.Cancel();
        var cts = _pending = new CancellationTokenSource();
        var version = ++_version;
        var filter = BuildFilter();
        var snapshot = _snapshot;
        var choice = _target.Current;

        LastRefresh = Task.Run(async () =>
        {
            if (!immediate)
                await Task.Delay(SearchDelay, cts.Token).ConfigureAwait(false);

            var installed = _source.InstalledFor(choice);
            var result = CatalogQuery.Run(snapshot, filter, installed);
            var favorites = filter.Favorites;
            var items = new ObservableCollection<CatalogItemViewModel>(result.Entries.Select(e => new CatalogItemViewModel(e, _icons.For(e.Package))
            {
                IsFavorite = favorites?.Contains(e.Package.Name) == true,
                Progress = _progress.For(e.Package.Name),
            }));

            _source.Prioritize(result.Entries.Where(e => e.Package.IsRefining).Take(60).Select(e => e.Package.Name));

            _ui.Post(() =>
            {
                if (version != _version)
                    return; // устаревший ответ
                var selected = _selectAfterRefresh ?? SelectedItem?.Name;
                foreach (var i in items)
                    Track(i);
                _swapping = true; // список подменяется: выбор на миг пуст — карточку не закрывать, запрос версий не прерывать
                Items = items;
                var match = selected is null ? null : items.FirstOrDefault(i => string.Equals(i.Name, selected, StringComparison.OrdinalIgnoreCase));
                if (match is not null || _selectAfterRefresh is null)
                    SelectedItem = match;
                _swapping = false;
                if (SelectedItem is null && Card.Item is not null)
                    Card.Show(null, _cardTarget);
                if (match is not null)
                    _selectAfterRefresh = null;
                IsEmpty = items.Count == 0 && !IsCacheEmpty;
                ShownCount = items.Count.ToString(CultureInfo.CurrentCulture);
                _totalPackages = result.TotalPackages;
                OnPropertyChanged(nameof(CounterCaption));
                CountText = result.PendingPackages > 0
                    ? string.Format(CultureInfo.CurrentCulture, Strings.Cat_CountPending, items.Count, result.TotalPackages, result.PendingPackages)
                    : string.Format(CultureInfo.CurrentCulture, Strings.Cat_Count, items.Count, result.TotalPackages);
                OnPropertyChanged(nameof(IsCompatibilityFilterOn));
            });
        }, cts.Token);
    }

    private bool _swapping;

    partial void OnSelectedItemChanged(CatalogItemViewModel? value)
    {
        if (value is null && _swapping)
            return;
        if (_clicking)
        {
            if (value is not null)
                value.IsSelected = true;
        }
        else
        {
            foreach (var i in Items)
                i.IsSelected = ReferenceEquals(i, value);
        }
        // Тот же пакет после обновления списка — карточку не перезагружаем, если цель не менялась.
        if (value is not null && Card.Item?.Name == value.Name && Equals(_cardTarget, _target.CurrentRelease))
        {
            Card.Update(value);
            return;
        }

        _cardTarget = _target.CurrentRelease;
        Card.Show(value, _cardTarget);
    }

    private RhinoRelease? _cardTarget;

    partial void OnSearchTextChanged(string value) => Refresh(immediate: false);

    partial void OnSelectedSortChanged(SortOption value)
    {
        OnPropertyChanged(nameof(IsSortedByName));
        Descending = value.DefaultDescending;
        Refresh(immediate: true);
    }

    partial void OnDescendingChanged(bool value) => Refresh(immediate: true);

    partial void OnShowWindowsChanged(bool value)
    {
        FiltersChanged();
        Refresh(immediate: true);
    }

    partial void OnShowMacChanged(bool value)
    {
        FiltersChanged();
        Refresh(immediate: true);
    }

    partial void OnHidePrereleaseChanged(bool value)
    {
        FiltersChanged();
        Refresh(immediate: true);
    }

    partial void OnOnlyInstalledChanged(bool value)
    {
        FiltersChanged();
        Refresh(immediate: true);
    }

    partial void OnOnlyWithUpdateChanged(bool value)
    {
        FiltersChanged();
        Refresh(immediate: true);
    }

    private void OnTargetChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_target.Current is null)
            return; // список Rhino пересобирается — выбор вернётся следующим событием
        if (e.PropertyName is nameof(TargetSelectorViewModel.CurrentRelease) or nameof(TargetSelectorViewModel.SelectedItem))
            Refresh(immediate: true);
    }
}
