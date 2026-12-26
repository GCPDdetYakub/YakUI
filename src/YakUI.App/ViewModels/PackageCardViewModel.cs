using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YakUI.App.Resources;
using YakUI.App.Services;
using YakUI.Core.Api;
using YakUI.Core.Archive;
using YakUI.Core.Catalog;
using YakUI.Core.Compat;
using YakUI.Core.Localization;
using YakUI.Core.Versioning;

namespace YakUI.App.ViewModels;

/// <summary>Данные карточки пакета: версии (кэш), владельцы (сервер), инспекция .yak, открытие ссылок.</summary>
public interface IPackageCardSource
{
    Task<CatalogResult<IReadOnlyList<PackageVersionInfo>>> GetVersionsAsync(string name, CancellationToken ct);

    /// <summary>0.4.17: версии из кэша — сразу, без сети; IsFresh — пакет на сервере не менялся. null — в кэше нет.</summary>
    (IReadOnlyList<PackageVersionInfo> Versions, bool IsFresh)? CachedVersions(string name) => null;

    /// <summary>Все версии с сервера вне очереди обхода каталога: одна попытка, ошибка — исключением.</summary>
    async Task<IReadOnlyList<PackageVersionInfo>> FetchVersionsAsync(string name, CancellationToken ct) =>
        (await GetVersionsAsync(name, ct).ConfigureAwait(false)).Value;

    /// <summary>Одна (последняя) версия — сервер отдаёт её быстро; null — не поддерживается.</summary>
    Task<PackageVersionInfo?> FetchVersionAsync(string name, string version, CancellationToken ct) => Task.FromResult<PackageVersionInfo?>(null);

    Task<IReadOnlyList<PackageOwner>> GetOwnersAsync(string name, CancellationToken ct);

    Task<YakInspection> InspectAsync(string url, string? filename, CancellationToken ct);

    bool OpenUrl(string? url);

    /// <summary>Поставить .yak в очередь загрузок (FR-36).</summary>
    void Download(YakUI.Core.Downloads.DownloadRequest request);

    /// <summary>Разбор архива уже есть в кэше (тогда наличие файла на сервере проверяется HEAD, FR-37a).</summary>
    bool IsInspectionCached(string url);

    /// <summary>FR-36c: «Показывать содержимое архива автоматически» (по умолчанию выключено).</summary>
    bool AutoInspectArchive => false;

    /// <summary>FR-30b: тип плагина по файлам установленной версии в выбранной версии Rhino; null — не установлен или не определить.</summary>
    PackageContentKind? InstalledKind(string name, string version) => null;

    /// <summary>0.4.18: среды главных сборок установленной версии — по файлам на диске; пусто — не определить.</summary>
    IReadOnlyList<string?> InstalledBuilds(string name, string version) => [];

    /// <summary>Среда .NET выбранного Rhino — по таблице 17a из настроек.</summary>
    TargetRuntime RuntimeOf(RhinoRelease target) => new DotNetRuntimeTable(DotNetRuntimeTable.Defaults).Resolve(target);

    /// <summary>0.4.19 (FR-32a): итог проверки по уже прочитанному файлу; null — не читался или не определить.</summary>
    FileVerdict? VerdictOf(string url, DistributionTag tag, RhinoRelease target) => null;

    /// <summary>0.4.19 (FR-32a): прочитать сборки файла и сравнить с целью; не удалось — null (действует метка).</summary>
    Task<FileVerdict?> CheckFileAsync(string url, string? filename, DistributionTag tag, RhinoRelease target, CancellationToken ct) => Task.FromResult<FileVerdict?>(null);

    /// <summary>0.4.19: среды главных сборок уже прочитанного файла.</summary>
    IReadOnlyList<string?> CheckedBuilds(string url) => [];

    /// <summary>0.4.19 (FR-32a): «В Rhino 7 у вас уже есть…» — плагин с тем же именем, но другой сборки; null — нет.</summary>
    string? SameNameNote(string name, RhinoRelease target) => null;

    /// <summary>0.4.19 (FR-57f): часть для Grasshopper 2 у установленного пакета.</summary>
    Core.Install.Gh2State Grasshopper2Of(string name, RhinoRelease target) => Core.Install.Gh2State.None;

    /// <summary>0.4.24: слежение за строками, верными только при открытом Rhino; null — нет (тесты).</summary>
    RhinoNotes? Notes => null;

    Task<UninstallOutcome?> EnableGrasshopper2Async(string name, RhinoRelease target) => Task.FromResult<UninstallOutcome?>(null);

    /// <summary>FR-37a: один HEAD; результат запоминается на время работы.</summary>
    Task<YakUI.Core.Downloads.RemoteFileState> CheckRemoteAsync(string url, string? filename, CancellationToken ct);

    /// <summary>Запомнить наличие или удаление, установленное свежим разбором архива.</summary>
    void RecordRemote(string url, YakUI.Core.Downloads.RemoteFileState state, string? filename);

    /// <summary>Файл уже лежит в папке загрузок (установка из него разрешена и при удалении с сервера).</summary>
    bool IsDownloaded(string url);

    /// <summary>Выбранная версия Rhino установлена — в её стандартный профиль можно ставить (FR-81e).</summary>
    bool IsInstallableTarget(RhinoRelease? target);

    /// <summary>
    /// Стандартная установка (AD-03, FR-50) фоновой операцией: файл из загрузок или скачанный, затем yak цели
    /// или встроенный установщик; после успеха обновляет «Установленные» и метки каталога.
    /// </summary>
    Task<YakUI.Core.Install.InstallResult> InstallAsync(CardInstallRequest request, CancellationToken ct);

    /// <summary>
    /// «Установить» с выбором режима (FR-40, FR-45): стандартный профиль — <see cref="InstallAsync"/>, своя папка или
    /// «только распаковать» — пользовательский путь. null — пользователь отменил.
    /// </summary>
    Task<UninstallOutcome?> InstallWithOptionsAsync(CardInstallRequest request);

    /// <summary>«Удалить» пакет из цели целиком (FR-48): подтверждение, удаление, обновление экранов; итог или null при отказе.</summary>
    Task<UninstallOutcome?> UninstallAsync(string package, RhinoRelease target);

    /// <summary>Закреплена ли версия пакета в цели (FR-58).</summary>
    bool IsPinned(string package, RhinoRelease? target);

    /// <summary>Обновление или откат установленного пакета на выбранную версию (FR-49, FR-58).</summary>
    Task<UninstallOutcome?> ChangeVersionAsync(string package, string? from, string version, RhinoRelease target);

    /// <summary>Закрепить активную версию или снять закрепление (FR-58, ОВ-19).</summary>
    Task<UninstallOutcome?> TogglePinAsync(string package, string? version, RhinoRelease target);

    /// <summary>«Переустановить» установленную версию заново (FR-49a): подтверждение, установка; итог или null при отказе.</summary>
    Task<UninstallOutcome?> ReinstallAsync(CardInstallRequest request) => Task.FromResult<UninstallOutcome?>(null);
}

/// <summary>Что ставит карточка: пакет, версия, выбранный по разделу 17 дистрибутив, цель.</summary>
public sealed record CardInstallRequest(string Package, string Version, PackageDistribution Distribution, DateTimeOffset? PublishedAt, RhinoRelease Target)
{
    /// <summary>«Переустановить» (FR-49a): та же версия заново встроенным установщиком с атомарной заменой папки.</summary>
    public bool Reinstall { get; init; }

    /// <summary>Подпапки сред из инспекции архива (FR-31) — для окна установки (FR-43).</summary>
    public IReadOnlyList<string> Frameworks { get; init; } = [];
}

/// <summary>Метки статуса совместимости для привязки классов стиля.</summary>
public abstract class StatusRow : ObservableObject
{
    protected StatusRow(CompatibilityStatus? status, DistributionTag? tag)
    {
        _byTag = status;
        StatusTag = tag;
    }

    private readonly CompatibilityStatus? _byTag;
    private FileVerdict? _verdict;

    public DistributionTag? StatusTag { get; }

    /// <summary>0.4.19 (FR-32a): итог проверки по файлу поверх метки.</summary>
    public FileVerdict? Verdict
    {
        get => _verdict;
        set
        {
            _verdict = value;
            OnPropertyChanged(string.Empty);
        }
    }

    public CompatibilityStatus? Status => CatalogItemViewModel.Effective(_byTag, Verdict);

    public string? StatusText => Status is { } s ? CatalogItemViewModel.StatusName(s, StatusTag) : null;

    public string? StatusTip => Status is { } s ? CatalogItemViewModel.StatusReason(s, StatusTag, Verdict) ?? StatusText : null;

    public bool IsNative => Status == CompatibilityStatus.Native;

    public bool IsBackward => Status == CompatibilityStatus.BackwardCompatible;

    public bool IsUnrestricted => Status == CompatibilityStatus.Unrestricted;

    public bool IsIncompatible => Status == CompatibilityStatus.Incompatible;

    public bool IsUnknown => Status == CompatibilityStatus.Unknown;
}

public sealed partial class DistributionRowViewModel : StatusRow
{
    /// <summary>FR-37a: сервер ответил 404/410 — файла больше нет.</summary>
    [ObservableProperty]
    private bool _isGone;

    public DistributionRowViewModel(PackageDistribution d, CompatibilityStatus? status, bool isBest)
        : base(status, d.Tag)
    {
        Distribution = d;
        Tag = CompatWords.Tag(d.Tag);
        Filename = d.Filename ?? "";
        Size = d.Size is { } s ? FormatSize(s) : "";
        IsBest = isBest;
    }

    public PackageDistribution Distribution { get; }

    public string Tag { get; }

    public string Filename { get; }

    public string Size { get; }

    /// <summary>Этот дистрибутив будет выбран для установки по 17.6.</summary>
    public bool IsBest { get; }

    /// <summary>Версия этого дистрибутива установлена в цель: метка «установлен» вместо «будет установлен».</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BestText), nameof(ShowBest))]
    private bool _isInstalledVersion;

    /// <summary>«Будет установлен» / «установлен»; проверка по файлу запретила установку — без плашки.</summary>
    public bool ShowBest => IsBest && (IsInstalledVersion || Status != CompatibilityStatus.Incompatible);

    public string BestText => IsInstalledVersion ? Strings.Card_InstalledDistribution : Strings.Card_BestDistribution;

    internal static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => L.T("Size.B", $"{bytes} Б"),
        < 1024 * 1024 => L.T("Size.KB", $"{bytes / 1024.0:0.#} КБ"),
        < 1024L * 1024 * 1024 => L.T("Size.MB", $"{bytes / 1024.0 / 1024:0.#} МБ"),
        _ => L.T("Size.GB", $"{bytes / 1024.0 / 1024 / 1024:0.##} ГБ"),
    };
}

public sealed class VersionRowViewModel : StatusRow
{
    public VersionRowViewModel(PackageVersionInfo info, CompatibilityStatus? status, RhinoRelease? target)
        : base(status, target is { } r ? CompatibilityRules.StatusTag(info.Distributions.Select(d => d.Tag), r) : null)
    {
        Info = info;
        Version = info.Version;
        Date = info.CreatedAt?.ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.CurrentCulture) ?? "";
        IsPrerelease = info.Prerelease;
        Tags = string.Join(", ", info.Distributions.Select(d => d.Tag.Original));

        var best = target is { } t ? CompatibilityRules.SelectBest(info.Distributions, d => d.Tag, t) : null;
        // 0.4.23: первым — тот, что будет установлен, остальные — в порядке сервера.
        Distributions = info.Distributions
            .OrderBy(d => ReferenceEquals(d, best) ? 0 : 1)
            .Select(d => new DistributionRowViewModel(d, target is { } tr ? CompatibilityRules.Evaluate(d.Tag, tr).Status : null, ReferenceEquals(d, best)))
            .ToList();
        Best = best ?? info.Distributions.FirstOrDefault(d => d.Tag.Platform != DistributionPlatform.Mac);
    }

    public PackageVersionInfo Info { get; }

    public string Version { get; }

    public string Date { get; }

    public bool IsPrerelease { get; }

    public string Tags { get; }

    public IReadOnlyList<DistributionRowViewModel> Distributions { get; }

    /// <summary>Дистрибутив для инспекции и установки: лучший по 17.6, без цели — первый не-Mac.</summary>
    public PackageDistribution? Best { get; }
}

/// <summary>
/// Карточка пакета (FR-30, FR-31, FR-33): описание, авторы и владельцы, сайт, ключевые слова, загрузки,
/// даты, зависимости, все версии с дистрибутивами и статусом для цели, инспекция архива частичным чтением.
/// </summary>
public sealed partial class PackageCardViewModel : ObservableObject
{
    private readonly IPackageCardSource _source;
    private readonly IUiDispatcher _ui;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _inspectCts;
    private RhinoRelease? _target;

    public PackageCardViewModel(IPackageCardSource source, IUiDispatcher ui)
    {
        _source = source;
        _ui = ui;
    }

    [ObservableProperty]
    private CatalogItemViewModel? _item;

    partial void OnItemChanged(CatalogItemViewModel? value)
    {
        OnPropertyChanged(nameof(HasRhinoPackagesPage));
        OnPropertyChanged(nameof(PluginTypeText));
        RefreshFavorite();
        Progress = value is null ? null : ProgressTracker?.For(value.Name) ?? value.Progress;
        RefreshReasons();
    }

    /// <summary>Ход установки выбранного пакета (FR-84a).</summary>
    [ObservableProperty]
    private PackageProgress? _progress;

    public InstallProgressTracker? ProgressTracker { get; init; }

    [ObservableProperty]
    private ObservableCollection<VersionRowViewModel> _versions = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DistributionsTitle))]
    private VersionRowViewModel? _selectedVersion;

    [ObservableProperty]
    private string? _owners;

    [ObservableProperty]
    private string? _downloads;

    [ObservableProperty]
    private string? _dependencies;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LoadingText))]
    private bool _isLoading;

    /// <summary>Строка над списком версий, пока идёт запрос: «Загружаю…» или «Обновляю…», если что-то уже показано.</summary>
    public string? LoadingText => !IsLoading ? null
        : Versions.Count == 0 ? Strings.Card_Loading
        : _onlyLatest ? Strings.Card_LoadingRest
        : Strings.Card_Updating;

    /// <summary>Показана только последняя версия: весь список ещё не пришёл.</summary>
    private bool _onlyLatest;

    [ObservableProperty]
    private string? _loadMessage;

    /// <summary>Сервер не ответил — под сообщением кнопка «Повторить».</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RetryLoadCommand))]
    private bool _loadFailed;

    [ObservableProperty]
    private bool _isInspecting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInspection), nameof(ContentKindText), nameof(FrameworksText), nameof(RhinoPluginsText),
        nameof(GhAssembliesText), nameof(GhUserObjectsText), nameof(GhDefinitionsText), nameof(ArchiveSizeText), nameof(UnsafeText), nameof(ManifestProblem))]
    private YakInspection? _inspection;

    [ObservableProperty]
    private string? _inspectionError;

    public bool HasHomepage => Item?.Entry.Package.HomepageUrl is not null;

    public string? HomepageUrl => Item?.Entry.Package.HomepageUrl;

    /// <summary>FR-30: адреса поля url по одному на строку; ссылка — только http(s).</summary>
    public IReadOnlyList<YakUI.Core.Catalog.UrlPart> HomepageParts => YakUI.Core.Catalog.UrlParts.Split(HomepageUrl);

    public string? DistributionsTitle => SelectedVersion is { } v ? string.Format(CultureInfo.CurrentCulture, Strings.Card_Distributions, v.Version) : null;

    public bool HasInspection => Inspection is not null;

    /// <summary>
    /// FR-30b: тип плагина под именем — по прочитанному архиву (ради типа архив не читается) или по файлам установленной
    /// версии, без выполнения кода; не определить — null (строки нет).
    /// </summary>
    public string? PluginTypeText => (Inspection?.ContentKind ?? InstalledKind) switch
    {
        PackageContentKind.Rhino => Strings.Card_Type_Rhino,
        PackageContentKind.Grasshopper => Strings.Card_Type_Grasshopper,
        PackageContentKind.Mixed => Strings.Card_Type_Mixed,
        _ => null,
    };

    /// <summary>
    /// 0.4.18: сборки выбранной версии — только под .NET 7 или .NET Framework, а Rhino на .NET 10. По прочитанному архиву
    /// (подпапки сред и ссылки сборок), у установленной версии — по её файлам; иначе — null.
    /// </summary>
    public string? RuntimeText => BlockedReason is null && _target is { } t && _source.RuntimeOf(t) is var runtime && Core.Install.PluginRuntime.BuiltForOld(Inspection?.Builds ?? (InstalledBuilds is { Count: > 0 } own ? own : CheckedBuilds), runtime) is { } old
        ? string.Format(CultureInfo.CurrentCulture, Strings.Runtime_Old, old, t.Major, runtime.DisplayName) : null;

    private IReadOnlyList<string?> InstalledBuilds =>
        Item is { Entry.InstalledVersion: { } iv } item && SelectedVersion?.Version == iv ? _source.InstalledBuilds(item.Entry.Package.Name, iv) : [];

    private IReadOnlyList<string?> CheckedBuilds => SelectedVersion?.Best?.Url is { } url ? _source.CheckedBuilds(url) : [];

    private PackageContentKind? InstalledKind =>
        Item is { Entry.InstalledVersion: { } iv } item ? _source.InstalledKind(item.Entry.Package.Name, iv) : null;

    public string? ContentKindText => Inspection?.ContentKind switch
    {
        PackageContentKind.Rhino => Strings.Card_Kind_Rhino,
        PackageContentKind.Grasshopper => Strings.Card_Kind_Grasshopper,
        PackageContentKind.Mixed => Strings.Card_Kind_Mixed,
        PackageContentKind.None => Strings.Card_Kind_None,
        _ => null,
    };

    public string? FrameworksText => Inspection is { } i
        ? (i.Frameworks.Count == 0 ? "—" : string.Join(", ", i.Frameworks.Select(f => f == "root" ? Strings.Card_FrameworkRoot : f)))
        : null;

    public string? RhinoPluginsText => Inspection is { } i ? (i.RhinoPlugins.Count == 0 ? "—" : string.Join("\n", i.RhinoPlugins)) : null;

    public string? GhAssembliesText => Inspection is { } i ? (i.GrasshopperAssemblies.Count == 0 ? "—" : string.Join("\n", i.GrasshopperAssemblies)) : null;

    /// <summary>FR-31: пользовательские объекты <c>.ghuser</c> — числом, до 5 — с именами.</summary>
    public string? GhUserObjectsText => Inspection is { } i ? CountText(i.GrasshopperUserObjects) : null;

    /// <summary>FR-31: определения <c>.gh</c> / <c>.ghx</c>.</summary>
    public string? GhDefinitionsText => Inspection is { } i ? CountText(i.GrasshopperDefinitions) : null;

    internal static string CountText(IReadOnlyList<string> files) => files.Count switch
    {
        0 => "—",
        <= 5 => string.Join("\n", files),
        _ => string.Format(CultureInfo.CurrentCulture, Strings.Card_FilesCount, files.Count),
    };

    public string? ArchiveSizeText => Inspection is { } i
        ? string.Format(CultureInfo.CurrentCulture, Strings.Card_ArchiveSizeValue,
            DistributionRowViewModel.FormatSize(i.ArchiveSize), DistributionRowViewModel.FormatSize(i.UncompressedSize), DistributionRowViewModel.FormatSize(i.BytesRead))
        : null;

    public string? UnsafeText => Inspection is { UnsafePaths.Count: > 0 } i
        ? string.Format(CultureInfo.CurrentCulture, Strings.Card_UnsafePaths, string.Join(", ", i.UnsafePaths))
        : null;

    public string? ManifestProblem => Inspection is { ManifestError: { } e } ? string.Format(CultureInfo.CurrentCulture, Strings.Card_ManifestMissing, e) : null;

    /// <summary>Последняя запущенная загрузка (для тестов).</summary>
    internal Task LastLoad { get; private set; } = Task.CompletedTask;

    internal Task LastInspection { get; private set; } = Task.CompletedTask;

    private (string Name, RhinoRelease? Target)? _appliedFor;

    /// <summary>Показать пакет для цели; повторный вызов с тем же пакетом пересчитывает статусы.</summary>
    public void Show(CatalogItemViewModel? item, RhinoRelease? target)
    {
        _target = target;
        _loadCts?.Cancel();
        _accepted.Clear();
        Item = item;
        OnPropertyChanged(nameof(HasHomepage));
        OnPropertyChanged(nameof(HomepageUrl));
        OnPropertyChanged(nameof(HomepageParts));
        Versions = [];
        SelectedVersion = null;
        Owners = null;
        Downloads = null;
        Dependencies = null;
        LoadMessage = null;
        LoadFailed = false;
        _onlyLatest = false;
        _appliedFor = null;
        IsLoading = false;
        DownloadMessage = null;
        InstallMessage = null;
        _uninstalled = false;
        InstallCommand.NotifyCanExecuteChanged();
        UninstallCommand.NotifyCanExecuteChanged();
        ChangeVersionCommand.NotifyCanExecuteChanged();
        TogglePinCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(IsPinned));
        OnPropertyChanged(nameof(PinButtonText));
        if (item is null)
            return;

        Load();
    }

    /// <summary>
    /// Тот же пакет после обновления каталога: метки и кнопки — по новым данным. Идущий запрос версий не прерывается
    /// (раньше каждое обновление каталога начинало его заново).
    /// </summary>
    public void Update(CatalogItemViewModel item)
    {
        var changed = Item?.Entry.Package.Summary.UpdatedAt != item.Entry.Package.Summary.UpdatedAt;
        Item = item;
        _uninstalled = false;
        InstallCommand.NotifyCanExecuteChanged();
        UninstallCommand.NotifyCanExecuteChanged();
        ChangeVersionCommand.NotifyCanExecuteChanged();
        TogglePinCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(IsPinned));
        OnPropertyChanged(nameof(PinButtonText));
        RefreshReasons();
        if (!IsLoading && (changed || (LoadFailed && _source.CachedVersions(item.Name) is { IsFresh: true })))
            Load();
    }

    /// <summary>0.4.17: окно пересоздано — запросы карточки отменить.</summary>
    public void Detach()
    {
        _loadCts?.Cancel();
        _inspectCts?.Cancel();
        _fitCts?.Cancel();
    }

    [RelayCommand(CanExecute = nameof(LoadFailed))]
    private void RetryLoad() => Load();

    /// <summary>
    /// 0.4.17 (FR-30): сразу — то, что в кэше; свежее — запрос не нужен. Иначе весь список запрашивается вне очереди обхода,
    /// а пока в кэше ничего нет — отдельно последняя версия (сервер отдаёт её быстро), чтобы пакет можно было поставить.
    /// </summary>
    private void Load()
    {
        if (Item is not { } item)
            return;
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        var name = item.Name;
        LoadFailed = false;
        LoadMessage = null;
        IsLoading = true;

        void OnUi(Action action) => _ui.Post(() =>
        {
            if (!cts.IsCancellationRequested)
                action();
        });

        var owners = Task.Run(async () =>
        {
            string text;
            try
            {
                var list = await _source.GetOwnersAsync(name, cts.Token).ConfigureAwait(false);
                text = list.Count == 0 ? "—" : string.Join(", ", list.Select(o => o.Name));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                text = Strings.Card_OwnersUnavailable;
            }

            OnUi(() => Owners = text);
        }, cts.Token);

        var versions = Task.Run(async () =>
        {
            var cached = _source.CachedVersions(name);
            if (cached is { } c)
            {
                OnUi(() =>
                {
                    Apply(c.Versions, onlyLatest: false);
                    IsLoading = !c.IsFresh;
                });
                if (c.IsFresh)
                    return;
            }

            var latest = cached is null && item.Entry.Package.Summary.Version is { Length: > 0 } v
                ? Task.Run(() => ShowLatestAsync(name, v, cts.Token, OnUi), cts.Token)
                : Task.CompletedTask;
            try
            {
                var all = await _source.FetchVersionsAsync(name, cts.Token).ConfigureAwait(false);
                OnUi(() =>
                {
                    IsLoading = false;
                    Apply(all, onlyLatest: false);
                });
            }
            catch (Exception e) when (e is not OperationCanceledException || !cts.IsCancellationRequested)
            {
                OnUi(() =>
                {
                    IsLoading = false;
                    LoadFailed = true;
                    LoadMessage = string.Format(CultureInfo.CurrentCulture, Strings.Card_LoadFailed, Reason(e))
                                  + (cached is not null ? " " + Strings.Card_Offline : _onlyLatest ? " " + Strings.Card_OnlyLatest : "");
                });
            }

            await latest.ConfigureAwait(false);
        }, cts.Token);
        LastLoad = Task.WhenAll(owners, versions);
    }

    private async Task ShowLatestAsync(string name, string version, CancellationToken ct, Action<Action> onUi)
    {
        try
        {
            if (await _source.FetchVersionAsync(name, version, ct).ConfigureAwait(false) is { } info)
                onUi(() =>
                {
                    if (Versions.Count > 0)
                        return; // полный список пришёл раньше
                    Apply([info], onlyLatest: true);
                    if (LoadFailed)
                        LoadMessage += " " + Strings.Card_OnlyLatest;
                });
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // не получилось — остаётся запрос всего списка и его сообщение
        }
    }

    /// <summary>Причина коротко: «HTTP 503», «превышено время ожидания», иначе текст ошибки.</summary>
    private static string Reason(Exception e) => (e as YakApiException ?? e.InnerException as YakApiException) switch
    {
        { StatusCode: { } code } => string.Create(CultureInfo.InvariantCulture, $"HTTP {(int)code}"),
        { InnerException: OperationCanceledException } => Strings.Card_Timeout,
        { InnerException: HttpRequestException h } => h.Message,
        _ => e.Message,
    };

    private void Apply(IReadOnlyList<PackageVersionInfo> versions, bool onlyLatest)
    {
        if (Item is not { } item)
            return;
        // Список уточнён — версия, выбранная пользователем, остаётся; для новой цели — «версия для цели».
        var chosen = _appliedFor == (item.Name, _target) ? SelectedVersion?.Version : null;
        if (_onlyLatest)
            chosen = null; // единственную версию выбрал YakUI, а не пользователь
        _appliedFor = (item.Name, _target);
        _onlyLatest = onlyLatest;
        var rows = versions
            .OrderByDescending(v => PackageVersion.TryParse(v.Version, out var pv) ? pv : null, Comparer<PackageVersion?>.Create((a, b) => a is null ? (b is null ? 0 : -1) : a.CompareTo(b)))
            .Select(v => new VersionRowViewModel(v, _target is { } t ? CompatibilityRules.EvaluateVersion(v.Distributions.Select(d => d.Tag), t) : null, _target))
            .ToList();
        if (_target is { } goal)
        {
            foreach (var r in rows.Where(r => r.Best?.Url is not null))
                SetVerdict(r, _source.VerdictOf(r.Best!.Url!, r.Best.Tag, goal));
        }

        Versions = new ObservableCollection<VersionRowViewModel>(rows);

        var latest = rows.FirstOrDefault()?.Info;
        var d = latest?.Downloads;
        Downloads = string.Format(CultureInfo.CurrentCulture, Strings.Card_DownloadsValue,
            item.Entry.Package.DownloadCount.ToString("N0", CultureInfo.CurrentCulture),
            (d?.LastDay ?? 0).ToString("N0", CultureInfo.CurrentCulture),
            (d?.LastWeek ?? 0).ToString("N0", CultureInfo.CurrentCulture),
            item.Entry.Package.DownloadsLastMonth.ToString("N0", CultureInfo.CurrentCulture));
        Dependencies = FormatDependencies(latest?.Dependencies);

        // По умолчанию — «версия для цели» из каталога.
        OnPropertyChanged(nameof(LoadingText));
        SelectedVersion = rows.FirstOrDefault(r => chosen is not null && r.Version == chosen)
                          ?? rows.FirstOrDefault(r => r.Version == item.Entry.TargetVersion) ?? rows.FirstOrDefault();
    }

    partial void OnSelectedVersionChanged(VersionRowViewModel? value)
    {
        OnPropertyChanged(nameof(RuntimeText));
        IsSelectedDownloaded = value?.Best?.Url is { } u && _source.IsDownloaded(u);
        UpdateAvailability();
        // FR-36c: архив читается только по кнопке; уже прочитанное (кэш) или включённая настройка — сразу.
        _pendingInspection = value?.Best;
        if (value?.Best?.Url is { } url && (_source.AutoInspectArchive || _source.IsInspectionCached(url)))
            Inspect(value.Best);
        else
        {
            _inspectCts?.Cancel();
            Inspection = null;
            InspectionError = null;
            IsInspecting = false;
        }

        OnPropertyChanged(nameof(CanShowArchive));
        ShowArchiveCommand.NotifyCanExecuteChanged();
        CheckFile();
    }

    private PackageDistribution? _pendingInspection;

    /// <summary>Кнопка «Показать содержимое архива» (FR-36c): есть что читать, ещё не прочитано и не читается.</summary>
    public bool CanShowArchive => _pendingInspection?.Url is not null && Inspection is null && !IsInspecting;

    [RelayCommand(CanExecute = nameof(CanShowArchive))]
    private void ShowArchive() => Inspect(_pendingInspection);

    partial void OnInspectionChanged(YakInspection? value)
    {
        NotifyArchiveButton();
        OnPropertyChanged(nameof(PluginTypeText));
        OnPropertyChanged(nameof(RuntimeText));
    }

    partial void OnIsInspectingChanged(bool value) => NotifyArchiveButton();

    private void NotifyArchiveButton()
    {
        OnPropertyChanged(nameof(CanShowArchive));
        ShowArchiveCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Инспекция выбранного дистрибутива частичным чтением (FR-31, FR-36b); результат кэшируется сервисом.</summary>
    private void Inspect(PackageDistribution? distribution)
    {
        _inspectCts?.Cancel();
        Inspection = null;
        InspectionError = null;
        if (distribution?.Url is not { } url)
        {
            IsInspecting = false;
            return;
        }

        var cts = _inspectCts = new CancellationTokenSource();
        IsInspecting = true;
        var row = SelectedVersion?.Distributions.FirstOrDefault(r => ReferenceEquals(r.Distribution, distribution));
        LastInspection = Task.Run(async () =>
        {
            YakInspection? result = null;
            string? error = null;
            var gone = false;
            var fromCache = _source.IsInspectionCached(url);
            try
            {
                result = await _source.InspectAsync(url, distribution.Filename, cts.Token).ConfigureAwait(false);
                if (fromCache)
                {
                    // FR-37a: разбор из кэша не говорит, жив ли файл, — один HEAD.
                    gone = await _source.CheckRemoteAsync(url, distribution.Filename, cts.Token).ConfigureAwait(false) == YakUI.Core.Downloads.RemoteFileState.Gone;
                }
                else
                {
                    // Свежий разбор уже прочитал файл по Range — значит, он есть.
                    _source.RecordRemote(url, YakUI.Core.Downloads.RemoteFileState.Exists, distribution.Filename);
                }
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                return;
            }
            catch (HttpRequestException e) when (e.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone)
            {
                gone = true;
                _source.RecordRemote(url, YakUI.Core.Downloads.RemoteFileState.Gone, distribution.Filename);
            }
            catch (Exception e)
            {
                error = e.Message;
            }

            var downloaded = _source.IsDownloaded(url);
            _ui.Post(() =>
            {
                if (cts.IsCancellationRequested)
                    return;
                IsInspecting = false;
                Inspection = result;
                InspectionError = gone ? Strings.Card_FileGone : error is null ? null : string.Format(CultureInfo.CurrentCulture, Strings.Card_InspectFailed, error);
                if (row is not null)
                    row.IsGone = gone;
                IsSelectedDownloaded = downloaded;
                UpdateAvailability();
            });
        });
    }

    [ObservableProperty]
    private string? _downloadMessage;

    /// <summary>Дистрибутив выбранной версии, который будет установлен, удалён с сервера (FR-37a).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadSelectedCommand))]
    private bool _isSelectedGone;

    /// <summary>Файл выбранного дистрибутива уже в папке загрузок.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstallFromDownloads))]
    private bool _isSelectedDownloaded;

    /// <summary>
    /// FR-37a: установка выбранного дистрибутива возможна — файл на сервере есть (или не проверен),
    /// либо удалён, но уже скачан. Кнопка «Установить» появится на шаге 2.9.
    /// </summary>
    public bool CanInstall => SelectedVersion?.Best is not null && (!IsSelectedGone || IsSelectedDownloaded);

    /// <summary>
    /// «Установить»: цель — установленный Rhino (FR-81e), дистрибутив выбран и не несовместим/не Mac-only
    /// (FR-23, раздел 17), файл доступен (FR-37a), другая установка не идёт.
    /// </summary>
    private bool CanInstallSelected() => InstallReason is null;

    // ---- Причины неактивности кнопок (FR-30a): подсказка при наведении; null — кнопка активна ----

    /// <summary>Общая причина для действий установки: идёт операция, цель не установлена, дистрибутив не подходит.</summary>
    private string? CommonReason()
    {
        if (Item is null)
            return Strings.Why_NoPackage;
        if (IsInstalling)
            return Strings.Why_Busy;
        if (_uninstalled)
            return Strings.Why_Refreshing;
        if (!_source.IsInstallableTarget(_target))
            return Strings.Card_InstallTargetHint;
        return null;
    }

    private string? DistributionReason()
    {
        if (SelectedVersion is not { } v)
            return Strings.Why_NoVersion;
        if (BlockedReason is { } blocked)
            return blocked;
        if (v.Best is null)
            return Strings.Why_NoDistribution;
        if (IsSelectedGone && !IsSelectedDownloaded)
            return Strings.Card_FileGone;
        if (v.Distributions.FirstOrDefault(r => ReferenceEquals(r.Distribution, v.Best)) is not { IsIncompatible: false, IsUnknown: false })
            return Strings.Why_NoDistribution;
        return null;
    }

    private bool SelectedIsInstalled => Item?.Entry.InstalledVersion is { } installed && SelectedVersion is { } v
                                        && YakUI.Core.Install.BuiltInInstaller.SameVersion(installed, v.Version);

    /// <summary>Выбранная версия уже установлена — вместо «Установить» показывается «Переустановить».</summary>
    public bool ShowReinstall => SelectedIsInstalled;

    public string? InstallReason => CommonReason()
        ?? (Item?.Entry.InstalledVersion is not null
            ? (SelectedIsInstalled ? Strings.Why_VersionInstalled : Strings.Why_UseChangeVersion)
            : DistributionReason());

    public string? ReinstallReason => CommonReason() ?? (SelectedIsInstalled ? DistributionReason() : Strings.Why_VersionNotInstalled);

    public string? ChangeVersionReason => CommonReason()
        ?? (Item?.Entry.InstalledVersion is null ? Strings.Why_NotInstalledUseInstall
            : SelectedIsInstalled ? Strings.Why_VersionInstalledPickOther
            : DistributionReason());

    public string? PinReason => CommonReason() ?? (Item?.Entry.InstalledVersion is null ? Strings.Why_NotInstalled : null);

    public string? UninstallReason => PinReason;

    public string? DownloadReason => Item is null ? Strings.Why_NoPackage
        : SelectedVersion?.Best is null ? Strings.Why_NoDistribution
        : IsSelectedGone ? Strings.Card_FileGone
        : null;

    /// <summary>Обновить подсказки и доступность кнопок.</summary>
    private void RefreshReasons()
    {
        foreach (var name in new[] { nameof(InstallReason), nameof(ReinstallReason), nameof(ChangeVersionReason), nameof(PinReason),
                     nameof(UninstallReason), nameof(DownloadReason), nameof(ShowReinstall) })
            OnPropertyChanged(name);
        ReinstallCommand.NotifyCanExecuteChanged();
        RefreshPassport();
        RefreshFit();
        if (SelectedVersion is { } v)
        {
            foreach (var d in v.Distributions)
                d.IsInstalledVersion = d.IsBest && SelectedIsInstalled;
        }
    }

    partial void OnIsInstallingChanged(bool value) => RefreshReasons();

    private bool CanReinstall() => ReinstallReason is null;

    /// <summary>«Переустановить» (FR-49a): та же версия заново, с подтверждением.</summary>
    [RelayCommand(CanExecute = nameof(CanReinstall))]
    private async Task Reinstall()
    {
        if (Item is not { } item || SelectedVersion is not { Best: { } best } v || _target is not { } target)
            return;

        IsInstalling = true;
        InstallMessage = string.Format(CultureInfo.CurrentCulture, Strings.Card_Installing, item.Name, v.Version);
        try
        {
            var outcome = await _source.ReinstallAsync(new CardInstallRequest(item.Name, v.Version, best, v.Info.CreatedAt, target) { Reinstall = true });
            InstallMessage = outcome?.Message;
            if (outcome is { Succeeded: true })
                _uninstalled = true;
        }
        catch (Exception e)
        {
            InstallMessage = string.Format(CultureInfo.CurrentCulture, Strings.Card_InstallFailed, e.Message);
        }
        finally
        {
            IsInstalling = false;
        }
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand), nameof(UninstallCommand), nameof(ChangeVersionCommand), nameof(TogglePinCommand))]
    private bool _isInstalling;

    /// <summary>
    /// «Сменить на эту версию» (FR-49): пакет установлен в цель, выбрана другая версия с подходящим дистрибутивом.
    /// </summary>
    private bool CanChangeVersion() => ChangeVersionReason is null;

    [RelayCommand(CanExecute = nameof(CanChangeVersion))]
    private async Task ChangeVersion()
    {
        if (Item is not { } item || SelectedVersion is not { } v || _target is not { } target)
            return;
        if (!await FitConfirmedAsync())
            return;
        IsInstalling = true;
        try
        {
            if (await _source.ChangeVersionAsync(item.Name, item.Entry.InstalledVersion, v.Version, target) is { } outcome)
            {
                InstallMessage = outcome.Message;
                _uninstalled = outcome.Succeeded; // метки каталога обновятся после пересканирования
            }
        }
        finally
        {
            IsInstalling = false;
            ChangeVersionCommand.NotifyCanExecuteChanged();
        }
    }

    public bool IsPinned => Item is { } i && _source.IsPinned(i.Name, _target);

    public string PinButtonText => IsPinned ? Strings.Card_Unpin : Strings.Card_Pin;

    private bool CanTogglePin() => PinReason is null;

    [RelayCommand(CanExecute = nameof(CanTogglePin))]
    private async Task TogglePin()
    {
        if (Item is not { } item || _target is not { } target)
            return;
        if (await _source.TogglePinAsync(item.Name, item.Entry.InstalledVersion, target) is { } outcome)
            InstallMessage = outcome.Message;
        OnPropertyChanged(nameof(IsPinned));
        OnPropertyChanged(nameof(PinButtonText));
    }

    [ObservableProperty]
    private string? _installMessage;

    /// <summary>0.4.24: Rhino закрыли — строки, верные только при открытом Rhino, меняются на итог.</summary>
    partial void OnInstallMessageChanged(string? value)
    {
        if (RhinoNotes.Compact(value) is var text && text != value)
            InstallMessage = text;
        else if (_source.Notes is { } notes)
            _ = notes.FollowAsync(value, Item?.Name, _target, () => InstallMessage, t => InstallMessage = t);
    }

    /// <summary>Пакет удалён из цели в этой карточке (метки каталога обновятся после пересканирования).</summary>
    private bool _uninstalled;

    /// <summary>«Удалить»: пакет установлен в выбранную цель — установленный Rhino (FR-48, FR-81e).</summary>
    private bool CanUninstall() => UninstallReason is null;

    [RelayCommand(CanExecute = nameof(CanUninstall))]
    private async Task Uninstall()
    {
        if (Item is not { } item || _target is not { } target)
            return;
        IsInstalling = true;
        try
        {
            if (await _source.UninstallAsync(item.Name, target) is { } outcome)
            {
                InstallMessage = outcome.Message;
                _uninstalled = outcome.Succeeded;
            }
        }
        finally
        {
            IsInstalling = false;
            UninstallCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Установка в профиль текущего пользователя выбранной в списке целей версии Rhino (FR-40).</summary>
    [RelayCommand(CanExecute = nameof(CanInstallSelected))]
    private async Task Install()
    {
        if (Item is not { } item || SelectedVersion is not { Best: { } best } v || _target is not { } target)
            return;

        if (!await FitConfirmedAsync())
            return;
        IsInstalling = true;
        InstallMessage = string.Format(CultureInfo.CurrentCulture, Strings.Card_Installing, item.Name, v.Version);
        try
        {
            // Окно режима (FR-40, FR-45): стандартный профиль, своя папка или «только распаковать»; null — отмена.
            var outcome = await _source.InstallWithOptionsAsync(new CardInstallRequest(item.Name, v.Version, best, v.Info.CreatedAt, target)
            {
                Frameworks = Inspection?.Frameworks ?? [],
            });
            InstallMessage = outcome?.Message;
            if (outcome is { Succeeded: true })
                _uninstalled = true; // метки каталога обновятся после пересканирования
        }
        catch (Exception e)
        {
            InstallMessage = string.Format(CultureInfo.CurrentCulture, Strings.Card_InstallFailed, e.Message);
        }
        finally
        {
            IsInstalling = false;
        }
    }

    /// <summary>Итог стандартной установки одной строкой на пункт (способ, предупреждения, перезапуск).</summary>
    public static string FormatInstall(YakUI.Core.Install.InstallResult r)
    {
        var lines = new List<string>
        {
            string.Format(CultureInfo.CurrentCulture, Strings.Card_Installed, r.Name, r.Version,
                r.Method == YakUI.Core.Install.InstallMethod.Yak ? Strings.Card_InstallMethodYak : Strings.Card_InstallMethodBuiltIn),
        };
        lines.AddRange(r.Warnings);
        if (r.PendingRestart)
            lines.Add(Strings.Card_InstallRestart);
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Файл удалён с сервера, но есть в загрузках — установка только из него.</summary>
    public bool CanInstallFromDownloads => IsSelectedGone && IsSelectedDownloaded;

    private void UpdateAvailability()
    {
        IsSelectedGone = SelectedVersion is { Best: { } best } v && v.Distributions.Any(r => ReferenceEquals(r.Distribution, best) && r.IsGone);
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(CanInstallFromDownloads));
        DownloadSelectedCommand.NotifyCanExecuteChanged();
        InstallCommand.NotifyCanExecuteChanged();
        ChangeVersionCommand.NotifyCanExecuteChanged();
        RefreshReasons();
    }

    private bool CanDownloadSelected() => DownloadReason is null;

    /// <summary>FR-36: «Скачать .yak» — дистрибутив выбранной версии для текущей версии Rhino (тот, что будет установлен) — в папку загрузок.</summary>
    [RelayCommand(CanExecute = nameof(CanDownloadSelected))]
    private void DownloadSelected()
    {
        if (SelectedVersion?.Best is { } d)
            Enqueue([d]);
        else
            DownloadMessage = Strings.Card_NothingToDownload;
    }

    private void Enqueue(IReadOnlyList<PackageDistribution> distributions)
    {
        var names = new List<string>();
        foreach (var d in distributions.Where(d => d.Url is not null))
        {
            var file = d.Filename ?? Path.GetFileName(new Uri(d.Url!).LocalPath);
            _source.Download(new YakUI.Core.Downloads.DownloadRequest(d.Url!, file, Item?.Name, SelectedVersion?.Version, d.Tag.Original, d.Size, SelectedVersion?.Info.CreatedAt));
            names.Add(file);
        }

        DownloadMessage = names.Count == 0 ? Strings.Card_NothingToDownload : string.Format(CultureInfo.CurrentCulture, Strings.Card_DownloadQueued, string.Join(", ", names));
    }

    [RelayCommand]
    private void OpenHomepage(string? url) => _source.OpenUrl(url is { } u && YakUI.Core.Catalog.UrlParts.FirstLink(u) == u ? u : YakUI.Core.Catalog.UrlParts.FirstLink(HomepageUrl));

    /// <summary>FR-100a: страница пакета на rhinopackages.github.io (сайт сообщества); имя кодируется в адресе.</summary>
    internal static string RhinoPackagesUrl(string name) => RhinoPackagesHome + "package/" + Uri.EscapeDataString(name);

    /// <summary>Главная rhinopackages.github.io (FR-100a).</summary>
    internal const string RhinoPackagesHome = "https://rhinopackages.github.io/";

    public bool HasRhinoPackagesPage => Item is not null;

    [RelayCommand]
    private void OpenRhinoPackages()
    {
        if (Item is { } item)
            _source.OpenUrl(RhinoPackagesUrl(item.Entry.Package.Name));
    }

    /// <summary>Открыть адрес в системном браузере.</summary>
    internal void OpenUrl(string url) => _source.OpenUrl(url);

    /// <summary>FR-100: ссылка «Food4Rhino» всегда открывает главную в системном браузере.</summary>
    [RelayCommand]
    private void OpenFood4Rhino() => _source.OpenUrl(Food4RhinoHome);

    /// <summary>Главная Food4Rhino (FR-100).</summary>
    internal const string Food4RhinoHome = "https://www.food4rhino.com/en";

    /// <summary>Избранное (FR-22b); null — в тестах без сервиса.</summary>
    public FavoritesService? Favorites { get; init; }

    [ObservableProperty]
    private bool _isFavorite;

    public bool CanFavorite => Favorites is not null;

    /// <summary>Звёздочка выбранного пакета обновилась (в карточке, строке каталога или «Установленных»).</summary>
    public void RefreshFavorite() => IsFavorite = Item is { } i && Favorites?.Contains(i.Name) == true;

    [RelayCommand]
    private void ToggleFavorite()
    {
        if (Item is { } i)
            Favorites?.Toggle(i.Name);
    }

    internal static string FormatDependencies(JsonElement? deps)
    {
        if (deps is not { } d || d.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return Strings.Card_NoDependencies;
        if (d.ValueKind == JsonValueKind.Array)
        {
            var items = d.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : x.ToString()).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
            return items.Count == 0 ? Strings.Card_NoDependencies : string.Join(", ", items);
        }

        if (d.ValueKind == JsonValueKind.Object)
        {
            var items = d.EnumerateObject().Select(p => $"{p.Name} {p.Value}").ToList();
            return items.Count == 0 ? Strings.Card_NoDependencies : string.Join(", ", items);
        }

        return d.ToString();
    }
}
