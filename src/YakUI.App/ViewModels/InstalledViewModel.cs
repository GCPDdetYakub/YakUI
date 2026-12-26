using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YakUI.App.Resources;
using YakUI.App.Services;
using YakUI.Core.Archive;
using YakUI.Core.Catalog;
using YakUI.Core.Compat;
using YakUI.Core.Icons;
using YakUI.Core.Install;
using YakUI.Core.Targets;

namespace YakUI.App.ViewModels;

/// <summary>Данные экрана «Установленные».</summary>
public interface IInstalledSource
{
    IReadOnlyList<RhinoTarget> Targets { get; }

    /// <summary>Список из папок (packages, Libraries, UserObjects, scripts) — без ожидания yak.</summary>
    Task<InstalledOverview> GetAsync(RhinoTarget target, CancellationToken ct);

    /// <summary>
    /// 0.4.17: подмешать <c>yak list</c> в уже показанный список из папок; отличий нет — тот же объект.
    /// </summary>
    Task<InstalledOverview> MergeYakAsync(InstalledOverview overview, CancellationToken ct) => Task.FromResult(overview);

    /// <summary>0.4.13: отпечаток дат папок цели — для проверки при переходе в раздел; пусто — проверка не поддерживается.</summary>
    string Stamp(RhinoTarget target) => "";

    /// <summary>
    /// 0.4.15 (FR-57d): после удаления — оставшиеся копии модулей Python в scripts всех версий Rhino: спросить и убрать в
    /// Корзину. Возвращает строку для сообщения; null — ничего не осталось или пользователь отказался.
    /// </summary>
    Task<string?> RemovePythonLeftoversAsync(IReadOnlyList<string> modules) => Task.FromResult<string?>(null);

    /// <summary>0.4.16 (FR-57c): выбор из списка — «Привязать к плагину…»; -1 — отмена.</summary>
    Task<int> PickAsync(string title, string message, IReadOnlyList<string> items, string confirmText) => Task.FromResult(-1);

    /// <summary>0.4.16: ручная привязка группы объектов к плагину (settings.json, все версии Rhino).</summary>
    void BindGroup(string groupKey, string pluginKey) { }

    /// <summary>0.4.16: «Отвязать».</summary>
    void UnbindGroup(string groupKey) { }

    /// <summary>0.4.19 (FR-32a): итоги проверки по файлу; null — только метки.</summary>
    YakUI.Core.Archive.FileCompat? Files => null;

    /// <summary>0.4.19 (FR-32a): проверить по файлу версии, в которые могут обновиться пакеты списка; true — прочитано новое.</summary>
    Task<bool> CheckUpdatesAsync(InstalledOverview overview, CancellationToken ct) => Task.FromResult(false);

    /// <summary>0.4.13: причина сканирования — в журнал.</summary>
    void Note(string message) { }

    /// <summary>Текущий снимок каталога (для «обновление → X» и «показать в каталоге»).</summary>
    CatalogSnapshot Snapshot { get; }

    bool OpenFolder(string path);

    /// <summary>«Открыть исходный файл» (FR-55a): папка с выделенным файлом.</summary>
    bool RevealFile(string path) => OpenFolder(Path.GetDirectoryName(path) ?? path);
}

/// <summary>Группа «Установленных» (FR-55a).</summary>
public enum InstalledGroup
{
    /// <summary>Пакеты из каталога: обновления, «Обновить всё», откат.</summary>
    RhinoPackages,

    /// <summary>Импорт, архивы, «собран из архива», Libraries, своя папка — без проверки обновлений.</summary>
    ThirdParty,
}

/// <summary>Тег места установки (FR-55c): текст и подсказка (у manual — «все версии Rhino»).</summary>
public sealed record PlaceTagViewModel(string Text, string? Tip);

/// <summary>Строка списка установленного (FR-56).</summary>
public sealed partial class InstalledRowViewModel : ObservableObject, Controls.IColumnTips
{
    /// <summary>Звёздочка «Избранное» (FR-22b).</summary>
    [ObservableProperty]
    private bool _isFavorite;

    /// <summary>Выбранная плитка — рамка Accent (макет G, раздел 6).</summary>
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>Подпись внизу плитки: обновление, закрепление или источник импорта.</summary>
    public string? TileNote => UpdateTo is { } to ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Resources.Strings.Tile_UpdateTo, to)
        : PinnedText ?? (IsThirdParty ? SourceText
            : IsUnverified ? Resources.Strings.Inst_SourceUnverified : null);

    /// <summary>Панель «Сторонние» (FR-55b): решается по факту, см. <see cref="InstalledViewModel.Classify"/>.</summary>
    public bool IsThirdParty { get; }

    /// <summary>«Этой версии на сервере нет» (FR-55b): имя в каталоге есть, установленной версии — нет.</summary>
    public string? CatalogHint { get; }

    public bool HasCatalogHint => CatalogHint is not null;

    /// <summary>.yak пакета каталога, распознанный без сети (FR-101c).</summary>
    public bool IsUnverified => Item.ThirdPartyRecord?.Source == InstallSource.CatalogUnverified;

    public bool HasUpdate => UpdateTo is not null;

    // ---- Строка списка (FR-110g, п. 11): видно только отличие, остальное — в подсказках пометок ----

    /// <summary>«ожидает перезапуска» / «ожидает удаления»; обычное состояние не показывается.</summary>
    public string? StateText => Item.Status is InstalledStatus.PendingRestart or InstalledStatus.PendingRemoval ? StatusText : null;

    /// <summary>Столбец «Обновление»: новая версия, иначе закрепление, иначе «—» / «нет в каталоге».</summary>
    public string? UpdateCell => UpdateText ?? PinnedText ?? NotInCatalogText;

    /// <summary>Пометка «!»: то, что мешает плагину работать.</summary>
    public string? ProblemText => Lines(BlockedText, MotwText, PythonMissingText, MisplacedText, DuplicateText, DiscrepancyText);

    /// <summary>Пометка «i»: сведения («в каталоге есть пакет с таким именем», прежние версии).</summary>
    public string? NoteText => Lines(LoadText, Gh2Text, RuntimeShort is null ? null : RuntimeText, CatalogHint, Item.Status == InstalledStatus.Unknown ? StatusText : null, InactiveText);

    /// <summary>0.4.18: «Плагин собран под .NET 7 — в Rhino 8 на .NET 10 может работать с ошибками»; null — всё в порядке.</summary>
    public string? RuntimeText => Item.BuiltForOldRuntime is { } old
        ? string.Format(CultureInfo.CurrentCulture, Strings.Runtime_Old, old, Item.Target.Major, Item.Target.Runtime.DisplayName) : null;

    /// <summary>Короткая строка в плитке; полный текст — в подсказке.</summary>
    public string? RuntimeShort => Item.BuiltForOldRuntime is { } old && PluginRuntime.IsMarked(old) ? string.Format(CultureInfo.CurrentCulture, Strings.Runtime_OldShort, old) : null;

    private IReadOnlySet<int> _hiddenColumns = new HashSet<int>();

    /// <summary>Подсказка строки списка: полное имя, путь и сведения спрятанных столбцов (FR-110g, п. 10).</summary>
    public string RowTip => Lines(FullName, Tooltip,
        _hiddenColumns.Contains(2) && HasPlaces ? Strings.Inst_ColPlaces + ": " + string.Join(", ", Places.Select(p => p.Text)) : null,
        _hiddenColumns.Contains(3) && UpdateCell is { } u && u != "—" ? u : null) ?? "";

    public void SetHiddenColumns(IReadOnlySet<int> columns)
    {
        _hiddenColumns = columns;
        OnPropertyChanged(nameof(RowTip));
    }

    private static string? Lines(params string?[] texts) =>
        string.Join(Environment.NewLine, texts.Where(t => !string.IsNullOrEmpty(t))) is { Length: > 0 } s ? s : null;

    /// <summary>Даты для сортировки (FR-26): пакет каталога — с сервера, остальные — папка и файлы на диске.</summary>
    public DateTimeOffset? CreatedAt { get; init; }

    public DateTimeOffset? UpdatedAt { get; init; }

    /// <summary>Ход обновления (FR-84a); общий с каталогом и карточкой.</summary>
    public PackageProgress Progress { get; init; } = new();

    public InstalledRowViewModel(InstalledItem item, CatalogMatch match, PackageIconViewModel icon, bool showTarget, PinRecord? pin = null,
        bool? thirdParty = null, string? catalogHint = null)
    {
        IsThirdParty = thirdParty ?? item.IsThirdParty;
        CatalogHint = catalogHint;
        Pin = pin;
        PinnedText = pin is null ? null
            : item.ActiveVersion is { } active && !BuiltInInstaller.SameVersion(active, pin.Version)
                ? string.Format(CultureInfo.CurrentCulture, Strings.Lc_PinStale, pin.Version, active)
                : string.Format(CultureInfo.CurrentCulture, Strings.Lc_PinMark, pin.Version);
        // FR-55a: у сторонних нет проверки обновлений и «доступно обновление».
        UpdateTo = IsThirdParty ? null : match.UpdateTo;
        Item = item;
        Icon = icon;
        Name = item.Name;
        // FR-57c: local package (в packages, имени в каталоге нет) — без версии и служебного слова; package — как есть.
        Title = IsThirdParty && item.Loose is null && item.CustomRecord is null && item.Scope == InstalledScope.User
            ? LooseBinding.Clean(item.Name, out _)
            // 0.4.18: имя записанной установки взято из папки или архива — с заглавной буквы; имя из каталога ставит BuildRow.
            : item.CustomRecord is { Source: not InstallSource.Catalog } ? LooseBinding.Capital(item.Name)
            : item.Name;
        FullName = item.Loose is { AssemblyTitle: { } at } lp ? $"{lp.FullName ?? item.Name} ({at})" : item.Loose?.FullName ?? item.Name;
        Version = item.ActiveVersion ?? "?";
        InactiveText = item.InactiveVersions.Count > 0 ? string.Format(CultureInfo.CurrentCulture, Strings.Inst_Inactive, string.Join(", ", item.InactiveVersions)) : null;
        ModeText = item.Loose?.Kind == LooseKind.SettingsFolder ? Strings.Loose_RemoveInSettings
            : item.Loose is not null ? Strings.Inst_ModeCustom
            : item.CustomRecord?.Mode == InstallMode.GhLibraries ? Strings.Inst_ModeGhLibraries : item.Scope switch
        {
            InstalledScope.Custom => Strings.Inst_ModeCustom,
            InstalledScope.Unpacked => Strings.Inst_ModeUnpack,
            _ => Strings.Inst_ModeStandard,
        };
        SourceText = item.Loose is { } loose
            ? loose.Kind switch
            {
                LooseKind.Link => Strings.Loose_SourceLink,
                LooseKind.UserObjects => Strings.Loose_SourceUserObjects,
                LooseKind.SettingsFolder => Strings.Loose_SourceSettings,
                _ => Strings.Loose_SourceLibraries,
            }
            : item.CustomRecord is { } rec
            ? rec.Source switch
            {
                InstallSource.Food4Rhino => Strings.Inst_ImportF4R,
                InstallSource.File => Strings.Inst_ImportFile,
                _ => string.Format(CultureInfo.CurrentCulture, Strings.Inst_SourceCustom, rec.Root),
            }
            : item.ThirdPartyRecord is { } tp
                ? tp.Source switch
                {
                    InstallSource.Built => Strings.Inst_SourceBuilt,
                    InstallSource.Food4Rhino => Strings.Inst_ImportF4R,
                    InstallSource.CatalogUnverified => Strings.Inst_SourceUser + " · " + Strings.Inst_SourceUnverified,
                    _ => Strings.Inst_ImportFile,
                }
                : item.IsReadOnly ? Strings.Inst_SourceAllUsers : Strings.Inst_SourceUser;
        // FR-47 и FR-57: двойная установка / тот же .gha ещё в одном месте.
        DuplicateText = item.IsDuplicate ? Strings.Inst_Duplicate : item.LoadsTwice ? Strings.Inst_LoadsTwice : null;
        KindText = item.ContentKind switch
        {
            PackageContentKind.Rhino => Strings.Card_Kind_Rhino,
            PackageContentKind.Grasshopper => Strings.Card_Kind_Grasshopper,
            PackageContentKind.Mixed => Strings.Card_Kind_Mixed,
            _ => Strings.Card_Kind_None,
        };
        StatusText = item.Status switch
        {
            InstalledStatus.PendingRestart => Strings.Inst_StatusPendingRestart,
            InstalledStatus.PendingRemoval => Strings.Inst_StatusPendingRemoval,
            InstalledStatus.Unknown => Strings.Inst_StatusUnknown,
            _ => Strings.Inst_StatusActive,
        };
        IsPendingRestart = item.Status == InstalledStatus.PendingRestart;
        DiscrepancyText = item.Discrepancy switch
        {
            DiscrepancyKind.MissingInYakList => Strings.Inst_MissingInYakList,
            DiscrepancyKind.MissingInProfile => string.Format(CultureInfo.CurrentCulture, Strings.Inst_MissingInProfile, item.YakListVersion),
            DiscrepancyKind.VersionMismatch => string.Format(CultureInfo.CurrentCulture, Strings.Inst_VersionMismatch, item.ActiveVersion, item.YakListVersion),
            _ => null,
        };
        InCatalog = match.InCatalog;
        UpdateText = UpdateTo is { } u ? string.Format(CultureInfo.CurrentCulture, Strings.Cat_UpdateTo, u) : null;
        // Сторонние: обновления не проверяются — «—», а не «нет в каталоге».
        NotInCatalogText = IsThirdParty ? "—" : match.InCatalog ? null : Strings.Inst_NotInCatalog;
        // «все версии Rhino» — в подсказке тега manual (FR-55c); версия Rhino строки — только в сводке «Любая версия».
        TargetTitle = showTarget && !item.AllRhino ? item.Target.DisplayName : null;
        Places = item.Places.Select(t => new PlaceTagViewModel(t.Text(withRhino: showTarget), t.IsManual ? Strings.Inst_AllRhino : null)).ToList();
        Path = item.VersionDirectory ?? item.PackageDirectory;
        Tooltip = Lines(InstalledOverviewService.Describe(item), RuntimeText)!;
    }

    public InstalledItem Item { get; }

    public PackageIconViewModel Icon { get; }

    public string Name { get; }

    /// <summary>Имя строки для показа (FR-57c); <see cref="Name"/> — имя пакета для действий.</summary>
    public string Title { get; internal set; }

    /// <summary>Полное имя (папка как на диске) — в подсказке и для поиска (FR-57c).</summary>
    public string FullName { get; }

    /// <summary>Подсказка имени: полное имя и путь установки (путь в строке и плитке не показывается, FR-55c).</summary>
    public string TitleTip => FullName + Environment.NewLine + Path;

    /// <summary>FR-57c: «объекты привязаны по вкладке X» / «по имени папки»; null — не привязаны.</summary>
    public string? BoundText => Item.Loose?.BoundBy switch
    {
        null => null,
        "folder" => string.Format(CultureInfo.CurrentCulture, Strings.Loose_BoundFolder, Item.Loose.BoundObjects.Count),
        "guid" => string.Format(CultureInfo.CurrentCulture, Strings.Loose_BoundGuid, Item.Loose.BoundObjects.Count),
        var tab => string.Format(CultureInfo.CurrentCulture, Strings.Loose_BoundTab, tab["tab:".Length..], Item.Loose.BoundObjects.Count),
    };

    public bool HasBoundText => BoundText is not null;

    /// <summary>FR-57d: модули Python плагина в scripts.</summary>
    public string? PythonText => Item.PythonModules.Count == 0 ? null
        : string.Format(CultureInfo.CurrentCulture, Strings.Inst_PythonModules, string.Join(", ", Item.PythonModules.Select(System.IO.Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase)));

    public bool HasPythonText => PythonText is not null;

    /// <summary>FR-57d: ошибка «не хватает Python-модуля &lt;имя&gt;».</summary>
    public string? PythonMissingText => Item.MissingPythonModules.Count == 0 ? null
        : string.Format(CultureInfo.CurrentCulture, Strings.Inst_PythonMissing, string.Join(", ", Item.MissingPythonModules));

    public bool HasPythonMissing => PythonMissingText is not null;

    public string Version { get; }

    public string? InactiveText { get; }

    public string ModeText { get; }

    public string SourceText { get; }

    public bool IsReadOnly => Item.IsReadOnly;

    public string KindText { get; }

    public string StatusText { get; }

    public bool IsPendingRestart { get; }

    public string? DiscrepancyText { get; }

    public bool HasDiscrepancy => DiscrepancyText is not null;

    public bool InCatalog { get; }

    public string? UpdateText { get; }

    public string? NotInCatalogText { get; }

    /// <summary>Цель — только в сводке «Любая версия».</summary>
    public string? TargetTitle { get; }

    public string Path { get; }

    public string Tooltip { get; }

    /// <summary>Закреплённая версия (FR-58).</summary>
    public PinRecord? Pin { get; }

    public bool IsPinned => Pin is not null;

    /// <summary>«закреплена X» или «закреплена X, активна Y — изменено вне YakUI» (ОВ-19).</summary>
    public string? PinnedText { get; }

    public bool IsPinStale => Pin is not null && Item.ActiveVersion is { } a && !BuiltInInstaller.SameVersion(a, Pin.Version);

    public string? UpdateTo { get; }

    /// <summary>Пакет профиля пользователя, который можно менять (не «для всех», есть на диске).</summary>
    /// <summary>Пакет стандартного профиля пользователя, который есть на диске: массовые действия и закрепление (этап 4).</summary>
    public bool IsEditable => Item.Scope == InstalledScope.User && Item.Discrepancy != DiscrepancyKind.MissingInProfile;

    /// <summary>Установка по пользовательскому пути или «только распаковать» (этап 3, FR-46).</summary>
    public bool IsCustom => Item.CustomRecord is not null;

    /// <summary>FR-57b: «отключён открытым Revit 2025» — изменения этого плагина запрещены; null — нет.</summary>
    public string? BlockedText => Item.RirBlockedBy is { } e ? RirJournal.BlockedReason(e) : null;

    public bool IsBlocked => Item.RirBlockedBy is not null;

    /// <summary>FR-57a: .ghuser лежат в Libraries — Grasshopper их не загружает; null — всё на месте.</summary>
    public string? MisplacedText => Item.Loose is { MisplacedUserObjects.Count: > 0 } l
        ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Loose_Misplaced, l.MisplacedUserObjects.Count)
        : null;

    public bool HasMisplaced => MisplacedText is not null;

    /// <summary>Теги места установки (FR-55c), только на английском; при «Любой версии» — с номером Rhino.</summary>
    public IReadOnlyList<PlaceTagViewModel> Places { get; }

    public bool HasPlaces => Places.Count > 0;

    /// <summary>Плагин вне реестра YakUI (FR-57): удаление — в Корзину.</summary>
    public bool IsLoose => Item.Loose is not null;

    /// <summary>Галочка доступна: пакеты профиля (FR-59) и все сторонние (массовое удаление, FR-55a).</summary>
    public bool IsCheckable => IsEditable || IsCustom || (IsThirdParty && !IsReadOnly);

    /// <summary>FR-47: и в профиле, и по пользовательскому пути.</summary>
    public string? DuplicateText { get; }

    public bool HasDuplicate => DuplicateText is not null;

    /// <summary>Галочка выборочных действий (FR-59).</summary>
    [ObservableProperty]
    private bool _isChecked;
}

/// <summary>
/// Экран «Установленные» (11, FR-55…FR-58, FR-05). Для установленной цели — её профиль пользователя, профиль «для всех»
/// (только чтение) и сверка с <c>yak list</c>; для «Любой версии» — сводка по всем целям (FR-81e); для неустановленной —
/// пояснение. Две панели рядом (FR-55b): «Package Manager» и «Сторонние», группа — по факту.
/// </summary>
public sealed partial class InstalledViewModel : ScreenViewModel
{
    /// <summary>Избранное (FR-22b); null — в тестах без сервиса.</summary>
    public FavoritesService? Favorites { get; }

    private readonly InstallProgressTracker _progress;

    [RelayCommand]
    private void ToggleFavorite(InstalledRowViewModel? row)
    {
        if (row is not null)
            Favorites?.Toggle(row.Name);
    }

    private readonly IInstalledSource _source;
    private readonly TargetSelectorViewModel _target;
    private readonly IIconProvider _icons;
    private readonly IUiDispatcher _ui;
    private readonly UninstallCoordinator? _uninstall;
    private readonly LifecycleCoordinator? _lifecycle;
    private readonly CustomPathService? _paths;
    private readonly LoosePluginRemover? _loose;
    private readonly Func<Task<string?>>? _pickFile;
    private readonly Func<Task<string?>>? _pickFolder;
    private CancellationTokenSource? _cts;
    private List<InstalledRowViewModel> _all = [];

    public InstalledViewModel(IInstalledSource source, TargetSelectorViewModel target, IIconProvider icons, IUiDispatcher ui,
        UninstallCoordinator? uninstall = null, LifecycleCoordinator? lifecycle = null, CustomPathService? paths = null, Func<Task<string?>>? pickFile = null,
        Func<Task<string?>>? pickFolder = null, FavoritesService? favorites = null, InstallProgressTracker? progress = null,
        LoosePluginRemover? loose = null)
        : base(ScreenKind.Installed, Strings.Nav_Installed)
    {
        _loose = loose;
        Favorites = favorites;
        _progress = progress ?? new InstallProgressTracker(ui);
        if (favorites is not null)
        {
            favorites.Changed += OnFavoriteChanged;
        }

        _pickFolder = pickFolder;
        _paths = paths;
        _pickFile = pickFile;
        _uninstall = uninstall;
        _lifecycle = lifecycle;
        _source = source;
        _target = target;
        _icons = icons;
        _ui = ui;
        SortOptions = SortOption.All();
        _selectedSort = SortOptions[0];
        Packages = new InstalledPanelViewModel(this, InstalledGroup.RhinoPackages);
        ThirdParty = new InstalledPanelViewModel(this, InstalledGroup.ThirdParty);
        _active = Packages;
        _target.PropertyChanged += OnTargetChanged;
    }

    private void OnFavoriteChanged(string name) => _ui.Post(() =>
    {
        foreach (var r in Rows.Where(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)))
            r.IsFavorite = Favorites!.Contains(name);
        if (SelectedSort.Sort == CatalogSort.FavoritesFirst)
            ApplyFilter();
    });

    /// <summary>0.4.17: окно пересоздано или YakUI закрывается — скан остановить, от общих сервисов отписаться.</summary>
    public void Detach()
    {
        if (Favorites is { } f)
            f.Changed -= OnFavoriteChanged;
        _cts?.Cancel();
    }

    /// <summary>«Показать в каталоге» (FR-58): имя пакета.</summary>
    public event Action<string>? ShowInCatalogRequested;

    /// <summary>Левая панель «Package Manager» (FR-55b).</summary>
    public InstalledPanelViewModel Packages { get; }

    /// <summary>Правая панель «Сторонние» (FR-55b).</summary>
    public InstalledPanelViewModel ThirdParty { get; }

    private InstalledPanelViewModel _active;

    /// <summary>Панель, с которой работали последней (для общих команд и тестов).</summary>
    public InstalledPanelViewModel Active => _active;

    internal void Activate(InstalledPanelViewModel panel) => _active = panel;

    public InstalledPanelViewModel PanelOf(InstalledRowViewModel row) => row.IsThirdParty ? ThirdParty : Packages;

    /// <summary>Доля ширины «Package Manager» (FR-55b): по умолчанию 2 : 1, запоминается.</summary>
    [ObservableProperty]
    private double _packagesShare = 2.0 / 3;

    partial void OnPackagesShareChanged(double value)
    {
        var clamped = Math.Clamp(value, 0.2, 0.8);
        if (clamped != value)
            PackagesShare = clamped;
    }

    /// <summary>Все показанные строки: сначала «Package Manager», затем «Сторонние».</summary>
    public IReadOnlyList<InstalledRowViewModel> Rows => [.. Packages.Rows, .. ThirdParty.Rows];

    /// <summary>Выбранная строка последней активной панели; запись выбирает строку в её панели.</summary>
    public InstalledRowViewModel? SelectedRow
    {
        get => _active.SelectedRow;
        set
        {
            if (value is null)
            {
                _active.SelectedRow = null;
                return;
            }

            _active = PanelOf(value);
            _active.SelectedRow = value;
        }
    }

    /// <summary>Выделенные строки активной панели (галочки и выбранная).</summary>
    public IReadOnlyList<InstalledRowViewModel> Marked => _active.Marked;

    /// <summary>Щелчок по строке — в её панели.</summary>
    public void ClickRow(InstalledRowViewModel row, bool ctrl, bool shift) => PanelOf(row).ClickRow(row, ctrl, shift);

    // Действия со строками — командами активной панели.
    public IRelayCommand OpenFolderCommand => _active.OpenFolderCommand;

    public IRelayCommand OpenSourceFileCommand => _active.OpenSourceFileCommand;

    public IRelayCommand ShowInCatalogCommand => _active.ShowInCatalogCommand;

    public IAsyncRelayCommand UpdateCommand => _active.UpdateCommand;

    public IAsyncRelayCommand TogglePinCommand => _active.TogglePinCommand;

    public IAsyncRelayCommand UninstallCommand => _active.UninstallCommand;

    /// <summary>ОВ-19: Rhino цели сам обновляет пакеты при запуске.</summary>
    [ObservableProperty]
    private string? _autoUpdateText;

    /// <summary>Итог последнего удаления.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionHasDetails))]
    private string? _actionMessage;

    /// <summary>0.4.24: слежение за строками, верными только при открытом Rhino; null — нет (тесты).</summary>
    public RhinoNotes? Notes { get; init; }

    partial void OnActionMessageChanged(string? value)
    {
        if (RhinoNotes.Compact(value) is var text && text != value)
            ActionMessage = text;
        else if (Notes is { } notes)
            _ = notes.FollowAsync(value, package: null, SingleTarget?.Release, () => ActionMessage, t => ActionMessage = t);
    }

    /// <summary>п. 12в: в итоге есть ошибка — «Подробнее» ведёт в журнал, где полный вывод.</summary>
    public bool ActionHasDetails => ActionMessage is { } m && (m.Contains(Strings.Inst_FailedMarker, StringComparison.Ordinal) || m.Contains('✗'));

    /// <summary>«Подробнее» — экран «Журнал».</summary>
    public event Action? ShowJournalRequested;

    [RelayCommand]
    private void ShowDetails() => ShowJournalRequested?.Invoke();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpdateAllCommand), nameof(UpdateCheckedCommand), nameof(UninstallCheckedCommand),
        nameof(ImportFileCommand), nameof(ImportFolderCommand), nameof(ShareListCommand), nameof(ShareArchiveCommand))]
    private bool _isUninstalling;

    partial void OnIsUninstallingChanged(bool value)
    {
        Packages.Notify();
        ThirdParty.Notify();
    }

    [ObservableProperty]
    private string _filterText = "";

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string? _message;

    [ObservableProperty]
    private string? _runningText;

    [ObservableProperty]
    private string? _yakListProblem;

    [ObservableProperty]
    private string _countText = "";

    /// <summary>«С обновлением: N» справа от «Обновить» (число пакетов — в крупном счётчике, FR-110e).</summary>
    [ObservableProperty]
    private string? _updatesText;

    [ObservableProperty]
    private bool _showTargetColumn;

    internal Task LastRefresh { get; private set; } = Task.CompletedTask;

    /// <summary>0.4.19: файлы новых версий проверены — каталог обновляет «есть обновление».</summary>
    public event Action? UpdatesChecked;

    /// <summary>0.4.19 (FR-32a): последний известный список цели — для «у вас уже есть…» в карточке каталога.</summary>
    internal InstalledOverview? OverviewOf(YakUI.Core.Compat.RhinoRelease release)
    {
        lock (_scanned)
            return _scanned.FirstOrDefault(s => s.Key.Release == release).Value.Overview;
    }

    /// <summary>Последний результат по цели и отпечаток папок, при котором он получен (0.4.13).</summary>
    private readonly Dictionary<RhinoTarget, (string Stamp, InstalledOverview Overview, bool YakMerged)> _scanned = [];

    /// <summary>Идущее сканирование: цели и признак «полное» — повторный запрос того же не запускается.</summary>
    private (string Key, bool Full)? _inFlight;

    /// <summary>0.4.14: цели, чьи строки сейчас на экране; null — ещё ничего не показано (запуск).</summary>
    private string? _shownKey;

    /// <summary>Сколько раз сканировались цели (для тестов).</summary>
    internal int ScanCount { get; private set; }

    /// <summary>«СКАНИРОВАНИЕ RHINO 8 · …» в нижней строке, пока идёт явное сканирование; null — нет.</summary>
    [ObservableProperty]
    private string? _scanStatus;

    /// <summary>⟳ «Обновить»: полное сканирование.</summary>
    [RelayCommand]
    public void Refresh() => Refresh("⟳ «Обновить»", force: true);

    /// <summary>
    /// Переход в раздел (0.4.13): сканирования нет, если даты папок не изменились; изменились — тихий пересчёт
    /// изменившихся целей (разбор файлов — только изменённых, кэш по файлу).
    /// </summary>
    public void OnShown() => Refresh("переход в раздел", force: false);

    /// <summary>
    /// Пересчёт. <paramref name="force"/> — сканировать все цели (запуск, ⟳, установка / удаление / перенос);
    /// иначе — только те, у которых изменились даты папок, без полосы хода.
    /// </summary>
    public void Refresh(string reason, bool force)
    {
        var choice = _target.Current;
        if (choice is not null && choice.Kind != TargetChoiceKind.NotInstalled)
        {
            var list = choice.Kind == TargetChoiceKind.Installed ? [choice.Target!] : _source.Targets.ToList();
            var key = string.Join("|", list.Select(t => t.DisplayName));
            // Уже идёт сканирование тех же целей не слабее запрошенного — второй раз не запускается (двойной скан при запуске).
            if (_inFlight is { } f && f.Key == key && (f.Full || !force))
                return;
            // Без сканирования — только если на экране строки именно этих целей и папки не менялись (0.4.14).
            if (!force && _shownKey == key && list.All(t => _scanned.TryGetValue(t, out var s) && s.Stamp == _source.Stamp(t) && s.Stamp.Length > 0))
                return;
        }

        RefreshCore(reason, force);
    }

    private void RefreshCore(string reason, bool force)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var choice = _target.Current;
        Message = null;
        RunningText = null;
        YakListProblem = null;
        AutoUpdateText = null;
        CountText = "";

        if (choice is null || choice.Kind == TargetChoiceKind.NotInstalled)
        {
            ShowTargetColumn = false;
            _all = [];
            _shownKey = "";
            // 0.4.17: отменённый скан больше не «идёт» — иначе следующий запрос той же цели отбрасывался и список не появлялся.
            _inFlight = null;
            IsLoading = false;
            ScanStatus = null;
            ApplyFilter();
            Message = choice is null ? null : string.Format(CultureInfo.CurrentCulture, Strings.Inst_NotInstalledTarget, choice.Major);
            LastRefresh = Task.CompletedTask;
            return;
        }

        var targets = choice.Kind == TargetChoiceKind.Installed ? [choice.Target!] : _source.Targets.ToList();
        var summary = choice.Kind == TargetChoiceKind.AnyVersion;
        ShowTargetColumn = summary;
        // Прежние строки остаются до прихода новых. Полоса хода — только в нижней строке и только у явного сканирования.
        var inFlightKey = string.Join("|", targets.Select(t => t.DisplayName));
        _inFlight = (inFlightKey, force);
        var firstRun = _shownKey is null;
        // У цели нет результата в этом запуске — полный скан с полосой; строки другой цели не показываются,
        // вместо «Пусто» — «Сканирую…» до конца первого скана (0.4.14).
        var missing = targets.Any(t => !_scanned.ContainsKey(t));
        IsLoading = force || missing;
        if (missing && _shownKey != inFlightKey)
        {
            _all = [];
            ApplyFilter();
        }

        LastRefresh = Task.Run(async () =>
        {
            var overviews = new List<InstalledOverview>();
            var toMerge = new List<(int Index, string Stamp)>();
            foreach (var t in targets)
            {
                var stamp = _source.Stamp(t);
                (string Stamp, InstalledOverview Overview, bool YakMerged) prev;
                bool known;
                lock (_scanned)
                    known = _scanned.TryGetValue(t, out prev);
                if (!force && stamp.Length > 0 && known && prev.Stamp == stamp)
                {
                    if (!prev.YakMerged)
                        toMerge.Add((overviews.Count, stamp));
                    overviews.Add(prev.Overview);
                    continue;
                }

                var why = firstRun ? "запуск" : !known ? "первое сканирование (" + reason + ")" : force ? reason : reason + ": изменились папки на диске";
                _source.Note($"Сканирование «Установленных» · {t.DisplayName}: {why}.");
                if (IsLoading)
                    _ui.Post(() => ScanStatus = string.Format(CultureInfo.CurrentCulture, Strings.Inst_ScanStatus, "Rhino " + t.Major.ToString(CultureInfo.InvariantCulture)).ToUpper(CultureInfo.CurrentCulture));
                var overview = await _source.GetAsync(t, cts.Token).ConfigureAwait(false);
                ScanCount++;
                lock (_scanned)
                    _scanned[t] = (stamp, overview, false);
                toMerge.Add((overviews.Count, stamp));
                overviews.Add(overview);
            }

            // 0.4.17: сначала список из папок, затем yak list — когда придёт.
            Publish(overviews);
            var changed = false;
            foreach (var (index, stamp) in toMerge)
            {
                var merged = await _source.MergeYakAsync(overviews[index], cts.Token).ConfigureAwait(false);
                cts.Token.ThrowIfCancellationRequested();
                changed |= !ReferenceEquals(merged, overviews[index]);
                overviews[index] = merged;
                lock (_scanned)
                    _scanned[targets[index]] = (stamp, merged, true);
            }

            if (changed)
                Publish(overviews);

            // FR-32a: обновление предлагается после проверки файла новой версии.
            var read = false;
            foreach (var o in overviews)
                read |= await _source.CheckUpdatesAsync(o, cts.Token).ConfigureAwait(false);
            if (read)
            {
                Publish(overviews);
                _ui.Post(() => UpdatesChecked?.Invoke());
            }
        }, cts.Token);
        // Сбой или отмена — полоса и «идёт сканирование» не остаются висеть.
        _ = LastRefresh.ContinueWith(t => _ui.Post(() =>
        {
            if (!ReferenceEquals(_cts, cts))
                return;
            IsLoading = false;
            ScanStatus = null;
            _inFlight = null;
            if (t.Exception?.GetBaseException() is { } e)
            {
                _source.Note($"Сканирование «Установленных» не удалось: {e.Message}");
                Message = string.Format(CultureInfo.CurrentCulture, Strings.Status_Failed, e.Message);
            }
        }), TaskContinuationOptions.NotOnRanToCompletion);

        void Publish(IReadOnlyList<InstalledOverview> overviews)
        {
            var snapshot = _source.Snapshot;
            var pins = targets.ToDictionary(t => t, t => _lifecycle?.Backend.Pins(t) ?? new Dictionary<string, PinRecord>());
            // Libraries и своя папка записаны за одной версией, но видны во всех: в сводке «Любая версия» — один раз.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var rows = overviews.SelectMany(o => o.Items
                    .Where(i => !summary || i.CustomRecord is not { } rec || seen.Add(rec.Id + "|" + rec.Path))
                    .Select(i => BuildRow(i, snapshot, summary, i.Scope == InstalledScope.User ? pins[o.Target].GetValueOrDefault(i.Name) : null)))
                .ToList();
            foreach (var r in rows)
                r.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName != nameof(InstalledRowViewModel.IsChecked))
                        return;
                    PanelOf(r).OnRowChecked(r); // галочка у выделенной строки — у всех выделенных (FR-110g, п. 7)
                    _ui.Post(() => PanelOf(r).Notify());
                };
            var autoUpdate = _lifecycle is null ? [] : targets.Select(_lifecycle.AutoUpdateText).OfType<string>().ToList();
            var running = overviews.Where(o => o.Running.Count > 0).Select(o => FormatRunning(o))
                .Concat(overviews.Select(o => o.HostWarning).OfType<string>().Distinct()).ToList(); // FR-57b: Revit без Rhino
            var problems = overviews.Where(o => o.YakListProblem is not null).Select(o => o.YakListProblem!).Distinct().ToList();

            _ui.Post(() =>
            {
                if (cts.IsCancellationRequested)
                    return;
                IsLoading = false;
                ScanStatus = null;
                _inFlight = null;
                _all = rows;
                _shownKey = inFlightKey;
                RunningText = running.Count == 0 ? null : string.Join("\n", running);
                AutoUpdateText = autoUpdate.Count == 0 ? null : string.Join("\n", autoUpdate);
                YakListProblem = problems.Count == 0 ? null : string.Format(CultureInfo.CurrentCulture, Strings.Inst_YakListProblem, string.Join(" ", problems));
                ApplyFilter();
            });
        }
    }

    /// <summary>
    /// FR-55b: пакет, чьё имя есть в каталоге (включая пре-релизы), — «Package Manager» с проверкой обновлений, кто бы его ни
    /// поставил; этой версии в каталоге нет — пометка. «Собран из архива», Libraries и своя папка — всегда «Сторонние»; имени
    /// в каталоге нет — «Сторонние». Пока каталог не загружен — по реестру установок. Размер и SHA здесь не сверяются (только FR-101c).
    /// </summary>
    internal static (bool ThirdParty, string? Hint) Classify(InstalledItem item, CatalogSnapshot snapshot)
    {
        if (item.Loose is not null)
            return (true, snapshot.ByName.ContainsKey(item.Name) ? Strings.Inst_NameInCatalog : null); // FR-57
        if (item.CustomRecord is not null || item.ThirdPartyRecord?.Source == InstallSource.Built)
            return (true, null);
        if (snapshot.Packages.Count == 0)
            return (item.IsThirdParty, null);
        if (!snapshot.ByName.TryGetValue(item.Name, out var package))
            return (true, null);
        var missing = package.HasVersionData && item.ActiveVersion is { } v && !package.Versions.Any(x => BuiltInInstaller.SameVersion(x.Text, v));
        return (false, missing ? Strings.Inst_VersionNotOnServer : null);
    }

    private InstalledRowViewModel BuildRow(InstalledItem item, CatalogSnapshot snapshot, bool summary, PinRecord? pin)
    {
        var match = InstalledOverviewService.MatchCatalog(snapshot, item.Name, item.ActiveVersion, item.Target.Release, _source.Files);
        var catalogRequest = snapshot.ByName.TryGetValue(item.Name, out var package) ? IconRequests.For(package) : null;
        var icon = _icons.ForInstalled(new InstalledIconRequest(
            item.Name,
            item.ActiveVersion ?? "",
            item.VersionDirectory,
            item.Manifest?.Icon,
            item.Manifest?.IconUrl,
            catalogRequest));
        var (thirdParty, hint) = Classify(item, snapshot);
        var row = new InstalledRowViewModel(item, match, icon, summary, pin, thirdParty, hint)
        {
            IsFavorite = Favorites?.Contains(item.Name) == true,
            Progress = _progress.For(item.Name),
            CreatedAt = package is { HasVersionData: true } && !thirdParty ? package.CreatedAt : DiskDates(item).Created,
            UpdatedAt = package is { HasVersionData: true } && !thirdParty ? package.Versions.Max(v => v.CreatedAt) : DiskDates(item).Updated,
        };
        // FR-110h (9): имя пакета из каталога — как в каталоге, без чистки FR-57c (свои имена YakUI по-прежнему чистятся).
        if (CatalogName(snapshot, item) is { } name)
            row.Title = name;
        return row;
    }

    /// <summary>Написание имени в каталоге: по имени строки или по полному имени (папка, файл) до чистки; null — в каталоге нет.</summary>
    internal static string? CatalogName(CatalogSnapshot snapshot, InstalledItem item)
    {
        if (snapshot.ByName.TryGetValue(item.Name, out var byName))
            return byName.Name;
        return item.Loose?.FullName is { } full && snapshot.ByName.TryGetValue(full, out var byFull) ? byFull.Name
            : item.Loose?.CleanName is { } clean && snapshot.ByName.TryGetValue(clean, out var byClean) ? byClean.Name : null;
    }

    private static (DateTimeOffset? Created, DateTimeOffset? Updated) DiskDates(InstalledItem item)
    {
        try
        {
            var path = item.VersionDirectory ?? item.PackageDirectory;
            var files = item.Loose is { Files.Count: > 0 } l ? l.Files
                : Directory.Exists(path) ? Directory.EnumerateFiles(path, "*", SearchOption.TopDirectoryOnly).ToList() : [];
            DateTimeOffset? created = Directory.Exists(path) ? Directory.GetCreationTimeUtc(path) : File.Exists(path) ? File.GetCreationTimeUtc(path) : null;
            return (created, files.Where(File.Exists).Select(f => (DateTimeOffset?)File.GetLastWriteTimeUtc(f)).Max());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (null, null);
        }
    }

    private static string FormatRunning(InstalledOverview o)
    {
        var who = string.Join(", ", o.Running.Select(r => r.IsInsideHost
            ? string.Format(CultureInfo.CurrentCulture, Strings.Inst_RunningInside, r.ProcessName)
            : string.Create(CultureInfo.InvariantCulture, $"PID {r.ProcessId}")));
        return string.Format(CultureInfo.CurrentCulture, Strings.Inst_Running, o.Target.DisplayName, who);
    }

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    // ---- Сортировка (FR-26): та же, что в каталоге ----

    public IReadOnlyList<SortOption> SortOptions { get; }

    [ObservableProperty]
    private SortOption _selectedSort;

    [ObservableProperty]
    private bool _descending;

    public bool IsSortedByName => SelectedSort.Sort == CatalogSort.Name;

    partial void OnSelectedSortChanged(SortOption value)
    {
        Descending = value.DefaultDescending;
        ApplyFilter();
        OnPropertyChanged(nameof(IsSortedByName)); // буквы шкалы — только по имени (FR-110d)
    }

    partial void OnDescendingChanged(bool value) => ApplyFilter();

    private List<InstalledRowViewModel> Sort(IEnumerable<InstalledRowViewModel> rows)
    {
        var byName = StringComparer.OrdinalIgnoreCase;
        return (SelectedSort.Sort switch
        {
            CatalogSort.Created => Descending ? rows.OrderByDescending(r => r.CreatedAt) : rows.OrderBy(r => r.CreatedAt),
            CatalogSort.Updated => Descending ? rows.OrderByDescending(r => r.UpdatedAt) : rows.OrderBy(r => r.UpdatedAt),
            CatalogSort.FavoritesFirst => rows.OrderByDescending(r => r.IsFavorite),
            _ => Descending ? rows.OrderByDescending(r => r.Title, byName) : rows.OrderBy(r => r.Title, byName),
        }).ThenBy(r => r.Title, byName).ToList();
    }

    private void ApplyFilter()
    {
        var f = FilterText.Trim();
        var visible = f.Length == 0 ? _all : _all.Where(r => r.Name.Contains(f, StringComparison.OrdinalIgnoreCase) || r.Title.Contains(f, StringComparison.OrdinalIgnoreCase)
                                                           || r.DeckParts.Any(p => p.Title.Contains(f, StringComparison.OrdinalIgnoreCase)) // 0.4.16: «honeybee» находит колоду Ladybug
                                                             || r.FullName.Contains(f, StringComparison.OrdinalIgnoreCase)).ToList(); // поиск — по обоим именам (FR-57c)
        // FR-57c (5): одинаковые имена у строк local package — вернуть полное имя пакета.
        foreach (var dup in visible.GroupBy(r => r.Title, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            foreach (var r in dup.Where(r => !string.Equals(r.Title, r.Name, StringComparison.OrdinalIgnoreCase)))
                r.Title = LooseBinding.Capital(r.Name);
        }

        visible = Sort(visible);
        Packages.SetRows(visible.Where(r => !r.IsThirdParty).ToList(), IsLoading);
        ThirdParty.SetRows(visible.Where(r => r.IsThirdParty).ToList(), IsLoading);
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(SelectedRow));
        ShareListCommand.NotifyCanExecuteChanged();
        ShareArchiveCommand.NotifyCanExecuteChanged();
        var updates = visible.Count(r => r.UpdateText is not null);
        UpdateAllCommand.NotifyCanExecuteChanged();
        UpdatesText = updates > 0 ? string.Format(CultureInfo.CurrentCulture, Strings.Inst_UpdatesOnly, updates) : null;
        CountText = updates > 0
            ? string.Format(CultureInfo.CurrentCulture, Strings.Inst_CountWithUpdates, visible.Count, updates)
            : string.Format(CultureInfo.CurrentCulture, Strings.Inst_Count, visible.Count);
        Message = null; // пустая панель пишет «Пусто» сама; общее сообщение — только для неустановленной версии Rhino
        ShownCount = visible.Count.ToString(CultureInfo.CurrentCulture);
        OnPropertyChanged(nameof(CounterCaption));
    }

    /// <summary>Крупный счётчик над панелями (FR-110e): сколько установленных пакетов показано всего.</summary>
    [ObservableProperty]
    private string _shownCount = "0";

    /// <summary>«УСТАНОВЛЕНО В RHINO 8.36»; для «Любой версии» — по всем Rhino.</summary>
    public string CounterCaption => _target.Current is { Kind: TargetChoiceKind.Installed, Target: { } t }
        ? string.Format(CultureInfo.CurrentCulture, Strings.Inst_Counter, t.MajorMinor)
        : _target.Current is { Kind: TargetChoiceKind.NotInstalled } c
            ? string.Format(CultureInfo.CurrentCulture, Strings.Inst_Counter, string.Create(CultureInfo.InvariantCulture, $"{c.Major}"))
            : Strings.Inst_CounterAll;

    // ---- Действия со строками панелей (FR-48, FR-49, FR-55a, FR-58) ----

    // Папку из настроек Grasshopper YakUI не удаляет: файл настроек не изменяется, папку убирают в Grasshopper.
    private bool CanRemove(InstalledRowViewModel row) => !row.IsBlocked && (row.IsLoose ? _loose is not null && row.Item.Loose!.Kind != LooseKind.SettingsFolder
        : row.IsCustom ? _paths is not null : _uninstall is not null && row.IsEditable);

    /// <summary>
    /// Удалить можно пакет из профиля пользователя, который есть на диске, и установку YakUI по реестру; профиль «для всех» —
    /// только чтение (FR-48). Несколько строк — одно подтверждение со списком (FR-55a).
    /// </summary>
    internal bool CanUninstallRows(IReadOnlyList<InstalledRowViewModel> rows) =>
        !IsUninstalling && rows.Count > 0 && rows.All(CanRemove) && (rows.Count == 1 || _paths is not null || rows.All(r => r.IsLoose));

    internal async Task UninstallRowsAsync(IReadOnlyList<InstalledRowViewModel> rows)
    {
        if (!CanUninstallRows(rows))
            return;
        // FR-57: только плагины вне реестра — одно подтверждение со списком, в Корзину.
        if (rows.All(r => r.IsLoose))
        {
            IsUninstalling = true;
            try
            {
                if (await _loose!.RemoveAsync(rows.Select(r => r.Item.Loose!).ToList()) is { } outcome)
                {
                    ActionMessage = outcome.Message;
                    if (outcome.Succeeded)
                        ActionMessage = Join(ActionMessage, await _source.RemovePythonLeftoversAsync(ModulesOf(rows)));
                }
            }
            finally
            {
                IsUninstalling = false;
            }

            Refresh("установка / удаление / перенос", force: true);
            return;
        }

        if (rows.Count > 1)
        {
            await UninstallManyAsync(rows);
            return;
        }

        var row = rows[0];
        IsUninstalling = true;
        try
        {
            var outcome = row.Item.CustomRecord is { } rec
                ? await _paths!.UninstallAsync(row.Item.Target, rec, parts: [.. row.Item.BoundGroups.Select(g => g.Location)])
                : await _uninstall!.UninstallAsync(row.Item.Target, row.Name, plugin: row.IsThirdParty);
            if (outcome is not null)
            {
                ActionMessage = outcome.Message;
                if (outcome.Succeeded)
                    ActionMessage = Join(ActionMessage, await _source.RemovePythonLeftoversAsync(ModulesOf(rows)));
            }
        }
        finally
        {
            IsUninstalling = false;
        }
    }

    /// <summary>Модули Python удаляемых строк (по реестру и по импортам объектов, FR-57d).</summary>
    private static IReadOnlyList<string> ModulesOf(IEnumerable<InstalledRowViewModel> rows) =>
        rows.SelectMany(r => r.Item.PythonModules.Concat((r.Item.CustomRecord?.Links ?? []).Where(l => l.EndsWith(".py", StringComparison.OrdinalIgnoreCase))))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static string? Join(string? a, string? b) => b is null ? a : a is null ? b : a + Environment.NewLine + b;

    /// <summary>
    /// Удалить выделенные строки (FR-55a): одно подтверждение со списком имён, затем Libraries / своя папка — по реестру,
    /// пакеты профиля — штатно по своим версиям Rhino.
    /// </summary>
    private async Task UninstallManyAsync(IReadOnlyList<InstalledRowViewModel> rows)
    {
        var text = string.Format(CultureInfo.CurrentCulture, Strings.Inst_ConfirmThirdParty, rows.Count) + Environment.NewLine
                   + string.Join(Environment.NewLine, rows.Select(r => $"• {r.Name} {r.Version} — {r.ModeText}"));
        if (!await _paths!.ConfirmAsync(text))
            return;

        IsUninstalling = true;
        var lines = new List<string>();
        try
        {
            if (rows.Where(r => r.IsLoose).Select(r => r.Item.Loose!).ToList() is { Count: > 0 } loose && _loose is not null
                && await _loose.RemoveAsync(loose) is { } looseOutcome)
                lines.Add(looseOutcome.Message);

            foreach (var r in rows.Where(r => r.Item.CustomRecord is not null))
            {
                if (await _paths.UninstallAsync(r.Item.Target, r.Item.CustomRecord!, confirmed: true, parts: [.. r.Item.BoundGroups.Select(g => g.Location)]) is { } outcome)
                    lines.Add(outcome.Message);
            }

            foreach (var group in rows.Where(r => r.Item.CustomRecord is null && !r.IsLoose).GroupBy(r => r.Item.Target))
            {
                if (_uninstall is not null && await _uninstall.UninstallManyAsync(group.Key, group.Select(r => r.Name).ToList(), confirmed: true) is { } outcome)
                    lines.Add(outcome.Message);
            }

            if (await _source.RemovePythonLeftoversAsync(ModulesOf(rows)) is { } py)
                lines.Add(py);
        }
        finally
        {
            IsUninstalling = false;
        }

        ActionMessage = string.Join(Environment.NewLine, lines);
        Refresh("установка / удаление / перенос", force: true);
    }

    internal bool CanMoveUserObjects(InstalledRowViewModel? row) => !IsUninstalling && _loose is not null && row is { HasMisplaced: true, IsBlocked: false };

    /// <summary>FR-57a: «Перенести в UserObjects» — только при закрытом Rhino, совпадающие имена — спросить.</summary>
    internal async Task MoveUserObjectsAsync(InstalledRowViewModel? row)
    {
        if (!CanMoveUserObjects(row))
            return;
        IsUninstalling = true;
        try
        {
            var userObjects = Path.Combine(Path.GetDirectoryName(row!.Item.Target.GrasshopperLibrariesDirectory.TrimEnd('\\'))!, "UserObjects");
            if (await _loose!.MoveUserObjectsAsync(row.Item.Loose!, userObjects) is { } outcome)
                ActionMessage = outcome.Message;
        }
        finally
        {
            IsUninstalling = false;
        }

        Refresh("установка / удаление / перенос", force: true);
    }

    /// <summary>Скопировать текст в буфер обмена (задаёт приложение).</summary>
    public Func<string, Task>? CopyText { get; set; }

    internal async Task CopyPathOf(InstalledRowViewModel? row)
    {
        if (row is null || CopyText is null)
            return;
        await CopyText(row.Path);
        ActionMessage = string.Format(CultureInfo.CurrentCulture, Strings.Inst_PathCopied, row.Path);
    }

    internal void OpenFolderOf(InstalledRowViewModel? row)
    {
        if (row is not null)
            _source.OpenFolder(row.Path);
    }

    internal void RevealSourceOf(InstalledRowViewModel? row)
    {
        if (row?.Item.SourceFile is { } f)
            _source.RevealFile(f);
    }

    internal void ShowInCatalogOf(InstalledRowViewModel? row)
    {
        if (row is not null)
            ShowInCatalogRequested?.Invoke(row.Name);
    }

    // ---- Этап 4: обновление, откат, закрепление, массовые действия (FR-49, FR-58, FR-59) ----

    private bool Busy => IsUninstalling;

    internal bool CanUpdateRow(InstalledRowViewModel? row) => !Busy && row is { UpdateTo: not null, IsBlocked: false }
        && (row.IsCustom ? _paths is not null && row.Item.CustomRecord!.Source == InstallSource.Catalog : _lifecycle is not null && row.IsEditable);

    /// <summary>«Обновить» пакет до самой новой подходящей версии (FR-49; по пользовательскому пути — тоже).</summary>
    internal Task UpdateRowAsync(InstalledRowViewModel? row) => RunAsync(row, r => r.Item.CustomRecord is { } rec
        ? _paths!.ChangeVersionAsync(r.Item.Target, rec, null)
        : _lifecycle!.ChangeVersionAsync(r.Item.Target, r.Name, r.Item.ActiveVersion, null));

    internal bool CanPinRow(InstalledRowViewModel? row) => _lifecycle is not null && !Busy && row is { IsEditable: true, IsThirdParty: false, IsBlocked: false };

    /// <summary>«Закрепить версию» / «Открепить» (FR-58; ОВ-19 — предупреждение).</summary>
    internal Task TogglePinRowAsync(InstalledRowViewModel? row) => RunAsync(row, r => r.IsPinned
        ? Task.FromResult<UninstallOutcome?>(_lifecycle!.Unpin(r.Item.Target, r.Name))
        : _lifecycle!.PinAsync(r.Item.Target, r.Name, r.Item.ActiveVersion));

    private bool CanImport() => _paths is not null && _pickFile is not null && !Busy;

    /// <summary>«Добавить файл…» (FR-101): импорт для выбранной установленной версии Rhino.</summary>
    [RelayCommand(CanExecute = nameof(CanImport))]
    private async Task ImportFile()
    {
        if (await _pickFile!() is { } file)
            await ImportAsync([file]);
    }

    private bool CanImportFolder() => _paths is not null && _pickFolder is not null && !Busy;

    /// <summary>«Добавить папку…» — пакет целиком (13a).</summary>
    [RelayCommand(CanExecute = nameof(CanImportFolder))]
    private async Task ImportFolder()
    {
        if (await _pickFolder!() is { } dir)
            await ImportAsync([dir]);
    }

    /// <summary>Импорт файлов (кнопка или перетаскивание в окно, FR-101).</summary>
    public async Task ImportAsync(IEnumerable<string> files)
    {
        if (_paths is null)
            return;
        IsUninstalling = true;
        var lines = new List<string>();
        try
        {
            foreach (var f in files)
            {
                if (await _paths.ImportAsync(f, SingleTarget) is { } outcome)
                    lines.Add(outcome.Message);
            }
        }
        finally
        {
            IsUninstalling = false;
        }

        if (lines.Count > 0)
            ActionMessage = string.Join(Environment.NewLine, lines);
        Refresh("установка / удаление / перенос", force: true);
    }

    /// <summary>Одна цель на экране (не «Любая версия»): массовые действия идут по ней.</summary>
    private RhinoTarget? SingleTarget => _target.Current is { Kind: TargetChoiceKind.Installed, Target: { } t } ? t : null;

    private IEnumerable<InstalledRowViewModel> PackageRows => _all.Where(r => !r.IsThirdParty);

    private bool CanUpdateAll() => _lifecycle is not null && !Busy && SingleTarget is not null && PackageRows.Any(r => r.IsEditable && r.UpdateTo is not null);

    /// <summary>«Обновить всё» (FR-59): все пакеты «Package Manager», кроме закреплённых.</summary>
    [RelayCommand(CanExecute = nameof(CanUpdateAll))]
    private Task UpdateAll() => BulkUpdate(PackageRows.Where(r => r.IsEditable && r.UpdateTo is not null).ToList(), selective: false);

    /// <summary>«… отмеченные» — только по галочкам; нет галочек — неактивны с причиной (FR-110g, п. 7).</summary>
    private bool CanBulkChecked() => !Busy && SingleTarget is not null && PackageRows.Any(r => r.IsChecked);

    /// <summary>Галочки изменились — пересчитать «… отмеченные» и «Поделиться».</summary>
    internal void NotifyChecked()
    {
        UpdateCheckedCommand.NotifyCanExecuteChanged();
        UninstallCheckedCommand.NotifyCanExecuteChanged();
        ShareListCommand.NotifyCanExecuteChanged();
        ShareArchiveCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShareReason));
    }

    [RelayCommand(CanExecute = nameof(CanBulkChecked))]
    private Task UpdateChecked() => BulkUpdate(PackageRows.Where(r => r.IsChecked && r.IsEditable && r.UpdateTo is not null && !r.IsPinned).ToList(), selective: true);

    /// <summary>Удалить отмеченные в «Package Manager» (FR-59): одно подтверждение с перечнем.</summary>
    [RelayCommand(CanExecute = nameof(CanBulkChecked))]
    private async Task UninstallChecked()
    {
        var rows = PackageRows.Where(r => r.IsChecked && r.IsEditable).ToList();
        if (_uninstall is null || SingleTarget is not { } target)
            return;
        if (rows.Count == 0)
        {
            ActionMessage = Strings.Lc_NothingChecked;
            return;
        }

        IsUninstalling = true;
        try
        {
            if (await _uninstall.UninstallManyAsync(target, rows.Select(r => r.Name).ToList()) is { } outcome)
                ActionMessage = outcome.Message;
        }
        finally
        {
            IsUninstalling = false;
        }
    }

    private async Task BulkUpdate(List<InstalledRowViewModel> rows, bool selective)
    {
        if (_lifecycle is null || SingleTarget is not { } target)
            return;
        if (selective && rows.Count == 0)
        {
            ActionMessage = Strings.Lc_NothingChecked;
            return;
        }

        IsUninstalling = true;
        try
        {
            var plan = rows.Select(r => (r.Name, r.Item.ActiveVersion ?? "?", r.UpdateTo!)).ToList();
            if (await _lifecycle.UpdateAllAsync(target, plan, selective) is { } outcome)
                ActionMessage = outcome.Message;
        }
        finally
        {
            IsUninstalling = false;
        }
    }

    private async Task RunAsync(InstalledRowViewModel? row, Func<InstalledRowViewModel, Task<UninstallOutcome?>> action)
    {
        if (row is null)
            return;
        IsUninstalling = true;
        try
        {
            if (await action(row) is { } outcome)
                ActionMessage = outcome.Message;
        }
        finally
        {
            IsUninstalling = false;
            Refresh("установка / удаление / перенос", force: true);
        }
    }

    private string? _targetKey;

    private void OnTargetChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TargetSelectorViewModel.SelectedItem))
        {
            // 0.4.17: список Rhino пересобирается (каталог построен) — выбор на миг пуст, затем тот же: скан не отменять,
            // галочки не снимать.
            if (_target.Current is not { } current || current.Key == _targetKey)
                return;
            _targetKey = current.Key;

            // Галочки и выделение не переносятся на другую версию Rhino.
            foreach (var r in _all)
            {
                r.IsChecked = false;
                r.IsSelected = false;
            }

            // Смена версии Rhino: уже сканированная цель — из последнего результата, если папки не менялись.
            Refresh("смена версии Rhino", force: false);
        }
    }
}
