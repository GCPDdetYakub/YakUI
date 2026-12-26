using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YakUI.Core.Catalog;

namespace YakUI.App.ViewModels;

/// <summary>Вид каталога (FR-110a): плитки по умолчанию или список.</summary>
public enum CatalogViewMode
{
    Tiles,
    List,
}

/// <summary>Ряд плиток: виртуализируется как одна строка списка (FR-110a, 1300+ пакетов).</summary>
public sealed record TileRow(int Index, IReadOnlyList<CatalogItemViewModel> Items);

/// <summary>Плитки, фильтры во всплывающем окне и шкала A–Z (FR-110a, FR-110c, FR-110d).</summary>
public sealed partial class CatalogViewModel
{
    public const int MinColumns = 2;
    public const int MaxColumns = 6;

    /// <summary>Сколько плиток помещается по ширине: минимальная ширина плитки 200, отступ 12; 3…6 колонок.</summary>
    public static int ColumnsFor(double width) =>
        double.IsFinite(width) && width > 0 ? Math.Clamp((int)((width + 12) / (200 + 12)), MinColumns, MaxColumns) : 4;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTiles), nameof(IsList))]
    private CatalogViewMode _viewMode = CatalogViewMode.Tiles;

    // Кнопки вида — радиокнопки (выбранную щелчком не снять); снятие отметки с другой кнопки ничего не меняет.
    public bool IsTiles
    {
        get => ViewMode == CatalogViewMode.Tiles;
        set
        {
            if (value)
                ViewMode = CatalogViewMode.Tiles;
        }
    }

    public bool IsList
    {
        get => ViewMode == CatalogViewMode.List;
        set
        {
            if (value)
                ViewMode = CatalogViewMode.List;
        }
    }

    /// <summary>Выбор вида сохраняется в настройках (устанавливает AppHost).</summary>
    public Action<CatalogViewMode>? ViewModeChanged { get; set; }

    partial void OnViewModeChanged(CatalogViewMode value) => ViewModeChanged?.Invoke(value);

    [RelayCommand]
    private void ShowTiles() => ViewMode = CatalogViewMode.Tiles;

    [RelayCommand]
    private void ShowList() => ViewMode = CatalogViewMode.List;

    [ObservableProperty]
    private int _columns = 4;

    partial void OnColumnsChanged(int value) => RebuildRows();

    /// <summary>Ряды плиток для виртуализированного списка.</summary>
    [ObservableProperty]
    private ObservableCollection<TileRow> _tileRows = [];

    partial void OnItemsChanged(ObservableCollection<CatalogItemViewModel> value)
    {
        RebuildRows();
        OnPropertyChanged(nameof(ScaleMarks));
    }

    private void RebuildRows()
    {
        var items = Items;
        var columns = Math.Max(1, Columns);
        var rows = new ObservableCollection<TileRow>();
        for (var i = 0; i < items.Count; i += columns)
            rows.Add(new TileRow(i / columns, items.Skip(i).Take(columns).ToList()));
        TileRows = rows;
    }

    /// <summary>Ряд, в котором плитка с этим индексом в списке.</summary>
    public int RowOf(int itemIndex) => Math.Max(0, itemIndex) / Math.Max(1, Columns);

    // ---- Фильтры (FR-110c): число включённых и «Сбросить» ----

    /// <summary>Число отмеченных флажков в окне фильтров.</summary>
    public int FilterCount =>
        new[] { ShowWindows, ShowMac, HidePrerelease, OnlyInstalled, OnlyWithUpdate, OnlyFavorites }
            .Count(b => b) + RhinoChecks.Count(c => c.IsChecked);

    public string FilterCountText => FilterCount.ToString(CultureInfo.CurrentCulture);

    /// <summary>FR-110c: значок с числом на «Фильтрах» — только когда включён хотя бы один фильтр.</summary>
    public bool HasFilterCount => FilterCount > 0;

    private bool _suppressRefresh;

    /// <summary>«Сбросить» — снимает все галочки (FR-22): показан весь каталог.</summary>
    [RelayCommand]
    private void ResetFilters()
    {
        _suppressRefresh = true;
        try
        {
            CheckedFilters = Array.Empty<string>();
        }
        finally
        {
            _suppressRefresh = false;
        }

        FiltersChanged();
        Refresh(immediate: true);
    }

    /// <summary>Сохранение отмеченных галочек в настройках (FR-22); вызывается при каждом изменении.</summary>
    public Action<IReadOnlyList<string>>? FiltersSaved { get; set; }

    /// <summary>Имена отмеченных галочек — для settings.json (FR-22); неизвестные имена пропускаются.</summary>
    public IReadOnlyList<string> CheckedFilters
    {
        get => FilterFlags().Where(f => f.Get()).Select(f => f.Name).ToList();
        set
        {
            var on = new HashSet<string>(value, StringComparer.Ordinal);
            var old = _suppressRefresh;
            _suppressRefresh = true;
            _loadingFilters = true;
            try
            {
                foreach (var f in FilterFlags())
                    f.Set(on.Contains(f.Name));
                FiltersChanged(); // счётчик — без сохранения (восстановление из настроек)
            }
            finally
            {
                _suppressRefresh = old;
                _loadingFilters = false;
            }
        }
    }

    private bool _loadingFilters;

    private IEnumerable<(string Name, Func<bool> Get, Action<bool> Set)> FilterFlags()
    {
        // 0.4.15: старые галочки совместимости (ShowNative…) в настройках не узнаются — сбрасываются.
        foreach (var c in RhinoChecks)
            yield return ("Rhino" + c.Major.ToString(CultureInfo.InvariantCulture), () => c.IsChecked, v => c.IsChecked = v);
        yield return (nameof(ShowWindows), () => ShowWindows, v => ShowWindows = v);
        yield return (nameof(ShowMac), () => ShowMac, v => ShowMac = v);
        yield return (nameof(HidePrerelease), () => HidePrerelease, v => HidePrerelease = v);
        yield return (nameof(OnlyInstalled), () => OnlyInstalled, v => OnlyInstalled = v);
        yield return (nameof(OnlyWithUpdate), () => OnlyWithUpdate, v => OnlyWithUpdate = v);
        yield return (nameof(OnlyFavorites), () => OnlyFavorites, v => OnlyFavorites = v);
    }

    private void FiltersChanged()
    {
        OnPropertyChanged(nameof(FilterCount));
        OnPropertyChanged(nameof(FilterCountText));
        OnPropertyChanged(nameof(HasFilterCount));
        if (!_loadingFilters && !_suppressRefresh)
            FiltersSaved?.Invoke(CheckedFilters);
    }

    // ---- Шкала A–Z (FR-110d) ----

    /// <summary>Сортировка по имени — переход по буквам, иначе — по доле списка.</summary>
    public bool IsSortedByName => SelectedSort.Sort == CatalogSort.Name;

    /// <summary>Индекс пакета для позиции шкалы 0…1 — пакет в той же доле списка (буквы стоят на тех же местах).</summary>
    public int IndexForScale(double fraction)
    {
        var items = Items;
        if (items.Count == 0)
            return -1;
        return Math.Min(items.Count - 1, (int)(Math.Clamp(fraction, 0, 1) * items.Count));
    }

    /// <summary>Позиция шкалы для пакета с этим индексом (обратное к <see cref="IndexForScale"/>).</summary>
    public double ScaleForIndex(int index)
    {
        var items = Items;
        if (items.Count == 0 || index < 0)
            return 0;
        return (double)Math.Min(index, items.Count - 1) / items.Count;
    }

    /// <summary>Буквы шкалы (FR-110d): только при сортировке по имени.</summary>
    public IReadOnlyList<YakUI.App.Controls.AzMark>? ScaleMarks =>
        IsSortedByName ? YakUI.App.Controls.AzMarks.Build(Items.Select(i => i.Name).ToList()) : null;
}
