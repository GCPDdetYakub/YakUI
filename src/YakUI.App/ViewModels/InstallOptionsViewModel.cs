using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YakUI.App.Resources;
using YakUI.Core.Compat;
using YakUI.Core.Install;
using YakUI.Core.Settings;
using YakUI.Core.Targets;

namespace YakUI.App.ViewModels;

/// <summary>
/// Выбор в окне установки: режим и папка (для своей папки и «только распаковать»), среда для ссылки .ghlink
/// (FR-43: пакеты с net48 и net7.0/net8.0), копировать ли найденные рядом зависимости одиночного файла (13a).
/// </summary>
public sealed record InstallChoice(InstallMode Mode, string? Root, DotNetRuntimeKind? Runtime = null, bool IncludeDependencies = true)
{
    /// <summary>«В Rhino как пакет» (FR-101b): отмеченные версии Rhino.</summary>
    public IReadOnlyList<RhinoTarget> Targets { get; init; } = [];

    /// <summary>
    /// FR-57d, FR-101e: Libraries и своя папка — отмеченные версии Rhino, в scripts которых кладутся Python-модули; null — режим
    /// «Packages» (модули — в <see cref="Targets"/>).
    /// </summary>
    public IReadOnlyList<RhinoTarget>? ScriptTargets { get; init; }

    /// <summary>FR-57g, FR-101e: Libraries и своя папка — версии Rhino без галочки, плагин в них не загружается.</summary>
    public IReadOnlyList<int> SkipMajors { get; init; } = [];

    /// <summary>Паспорт пакета после правки пользователем (FR-101b); null — готовый .yak.</summary>
    public PluginPassport? Passport { get; init; }
}

/// <summary>Версия Rhino в списке режима «как пакет»: неактивна с причиной, если несовместима или нет yak (FR-101b).</summary>
public sealed record TargetOption(RhinoTarget Target, string? Problem);

/// <summary>Сторонний плагин в окне установки (FR-101b): паспорт, версии Rhino, имя папки в Libraries.</summary>
public sealed record ThirdPartyInfo(PluginPassport? Passport, IReadOnlyList<TargetOption> Targets, string LibrariesName)
{
    /// <summary>Пояснения к имени: «как у установленного пакета», совпадение с пакетом каталога.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>Готовый .yak: сборки нет, паспорт не правится.</summary>
    public bool IsYak { get; init; }

    /// <summary>Версия того же пакета (тот же .gha), уже стоящая в этой версии Rhino (FR-101b); null — нет.</summary>
    public string? InstalledVersion { get; init; }

    /// <summary>Версия по дате сборки — для кнопки «Взять дату сборки» (FR-101b).</summary>
    public string? BuildDateVersion { get; init; }

    /// <summary>.yak распознан как пакет каталога (FR-101c): только выбор версий Rhino, без трёх режимов.</summary>
    public bool IsCatalog { get; init; }

    /// <summary>Распознан без сети — «не проверено с сервером» (FR-101c).</summary>
    public bool IsUnverified { get; init; }
}

/// <summary>Строка списка «Версии Rhino» (галочка).</summary>
public sealed partial class TargetCheckViewModel(TargetOption option, bool isCurrent) : ObservableObject
{
    public RhinoTarget Target { get; } = option.Target;

    /// <summary>Версия Rhino, выбранная в главном окне.</summary>
    public bool IsCurrent { get; } = isCurrent;

    public string Title => Target.DisplayName;

    public string? Problem { get; } = option.Problem;

    [ObservableProperty]
    private bool _isChecked;

    [ObservableProperty]
    private bool _isEnabled = true;
}

public sealed record RuntimeOption(DotNetRuntimeKind Kind, string Title);

/// <summary>Что известно окну установки о пакете.</summary>
public sealed record InstallOptionsContext(
    RhinoTarget Target,
    string Package,
    string Version,
    DistributionTag? Tag,
    bool StandardAllowed,
    bool InStandardProfile,
    bool InCustomPath,
    IReadOnlyList<RhinoTarget> AllTargets,
    IReadOnlyList<CustomRoot> Roots,
    string? LastRoot)
{
    /// <summary>Подпапки сред со сборками Grasshopper (net48, net7.0…).</summary>
    public IReadOnlyList<string> RuntimeFolders { get; init; } = [];

    /// <summary>Зависимости одиночного файла (13a).</summary>
    public DependencyReport Dependencies { get; init; } = DependencyReport.None;

    /// <summary>Архив или папка без .yak — доступен режим «Grasshopper Libraries» (FR-101a).</summary>
    public bool GhLibrariesAllowed { get; init; }

    /// <summary>В архиве есть .rhp: в Libraries и своей папке Rhino их не загрузит — «как пакет» по умолчанию.</summary>
    public bool HasRhp { get; init; }

    /// <summary>В архиве есть .ghuser: папка UserObjects общая, по версиям Rhino их не разделить.</summary>
    public bool HasUserObjects { get; init; }

    /// <summary>FR-101d: у источника пометка Windows «из интернета» — в окне строка, что она будет снята.</summary>
    public bool IsMarked { get; init; }

    /// <summary>Сторонний плагин (FR-101b): режим «В Rhino как пакет» с выбором версий Rhino и паспортом.</summary>
    public ThirdPartyInfo? ThirdParty { get; init; }
}

public sealed record ModeOption(InstallMode Mode, string Title, string Hint)
{
    /// <summary>Путь внутри <see cref="Hint"/> — переносится только по «\»; null — пути нет.</summary>
    public string? HintPath { get; init; }
}

/// <summary>
/// Окно установки. Сторонний плагин (FR-101e) — Libraries / Packages / пользовательская папка и одна группа «Версии Rhino»;
/// пакет каталога (FR-40, FR-45) — стандартный профиль / пользовательская папка / «только распаковать».
/// Последняя папка цели предлагается по умолчанию (FR-40). Предупреждения: ссылка .ghlink действует во всех версиях Rhino
/// с Grasshopper и где дистрибутив несовместим — будет ошибка загрузки (FR-43, 21.6); пакет уже стоит в другом режиме
/// для той же цели — возможна двойная загрузка (FR-47).
/// </summary>
public sealed partial class InstallOptionsViewModel : ObservableObject
{
    private readonly InstallOptionsContext _c;
    private readonly Func<Task<string?>>? _pickFolder;

    public InstallOptionsViewModel(InstallOptionsContext context, Func<Task<string?>>? pickFolder = null)
    {
        _c = context;
        _pickFolder = pickFolder;
        var third = context.ThirdParty;
        var librariesName = third?.LibrariesName ?? context.Package;
        var librariesPath = Path.Combine(context.Target.GrasshopperLibrariesDirectory, librariesName);
        var librariesMode = context.GhLibrariesAllowed ? new ModeOption(InstallMode.GhLibraries, Strings.Io_ModeGhLibraries,
            string.Format(CultureInfo.CurrentCulture, Strings.Io_ModeGhLibrariesHint, librariesPath)) { HintPath = librariesPath } : null;
        // FR-101b: сторонний плагин — (1) Libraries, (2) «В Rhino как пакет» (по умолчанию), (3) своя папка.
        // FR-101c (ТЗ v0.3.58): пакет каталога из .yak — все три режима, по умолчанию «как пакет».
        Modes = third is { IsCatalog: true }
            ? new ObservableCollection<ModeOption>(new[]
            {
                librariesMode,
                new ModeOption(InstallMode.Standard, Strings.Io_ModePackage, third.IsUnverified ? Strings.Io_ModeCatalogHint + " " + Strings.Io_ModeCatalogUnverified : Strings.Io_ModeCatalogHint),
                new ModeOption(InstallMode.Custom, Strings.Io_ModeCustom, Strings.Io_ModeCustomHint),
            }.OfType<ModeOption>())
            : third is not null
            ? new ObservableCollection<ModeOption>(new[]
            {
                librariesMode,
                new ModeOption(InstallMode.Standard, Strings.Io_ModePackage, Strings.Io_ModePackageHint),
                new ModeOption(InstallMode.Custom, Strings.Io_ModeCustom, Strings.Io_ModeCustomHint),
            }.OfType<ModeOption>())
            : new ObservableCollection<ModeOption>(new[]
            {
                context.StandardAllowed ? new ModeOption(InstallMode.Standard, Strings.Io_ModeStandard, string.Format(CultureInfo.CurrentCulture, Strings.Io_ModeStandardHint, context.Target.UserPackagesDirectory)) { HintPath = context.Target.UserPackagesDirectory } : null,
                librariesMode,
                new ModeOption(InstallMode.Custom, Strings.Io_ModeCustom, Strings.Io_ModeCustomHint),
                new ModeOption(InstallMode.Unpack, Strings.Io_ModeUnpack, Strings.Io_ModeUnpackHint),
            }.OfType<ModeOption>());
        Roots = new ObservableCollection<CustomRoot>(context.Roots);
        _selectedRoot = Roots.FirstOrDefault(r => SamePath(r.Path, context.LastRoot)) ?? Roots.FirstOrDefault();
        _selectedMode = Modes.FirstOrDefault(m => third is not null && m.Mode == InstallMode.Standard) ?? Modes[0];

        // FR-101e: одна группа «Версии Rhino» для всех режимов.
        TargetChecks = new ObservableCollection<TargetCheckViewModel>((third?.Targets ?? context.AllTargets.Select(t => new TargetOption(t, null)))
            .Select(o => new TargetCheckViewModel(o, string.Equals(o.Target.InstallPath, context.Target.InstallPath, StringComparison.OrdinalIgnoreCase))));
        ApplyModeToTargets();
        foreach (var t in TargetChecks)
            t.PropertyChanged += (_, _) => OnTargetCheckChanged();
        if (third?.Passport is { } passport)
        {
            _passportName = passport.Name;
            _passportVersion = passport.Version;
            _passportDescription = passport.Description ?? "";
            VersionSourceText = passport.VersionSource switch
            {
                PluginVersionSource.Grasshopper => Strings.Io_VersionFromGrasshopper,
                PluginVersionSource.BuildDate => Strings.Io_VersionFromBuildDate,
                PluginVersionSource.FileDate => Strings.Io_VersionFromFileDate,
                PluginVersionSource.FileVersion => Strings.Io_VersionFromFileVersion,
                PluginVersionSource.FolderName => Strings.Io_VersionFromFolderName,
                _ => Strings.Io_VersionDraft,
            };
            FileVersionText = passport.FileVersionHint is { } fv ? string.Format(CultureInfo.CurrentCulture, Strings.Io_FileVersionHint, fv) : null;
        }

        PassportNotes = third?.Notes ?? [];

        // FR-43 (21.6): у пакета сборки и под .NET Framework, и под .NET (Core) — одна ссылка в общей Libraries не подходит
        // всем средам, где запущен Rhino; стандартный профиль Rhino выбирает подпапку сам.
        var kinds = context.RuntimeFolders.Select(GhLinks.ParseFramework).OfType<(DotNetRuntimeKind Kind, Version Version)>().Select(f => f.Kind).ToHashSet();
        IsMultiRuntime = kinds.Count > 1;
        RuntimeOptions =
        [
            new(DotNetRuntimeKind.NetCore, Strings.Io_RuntimeCore),
            new(DotNetRuntimeKind.NetFramework, Strings.Io_RuntimeFx),
        ];
        _selectedRuntime = RuntimeOptions.First(o => o.Kind == DefaultRuntime(context.Target));
        Title = string.Format(CultureInfo.CurrentCulture, third is null ? Strings.Io_Title : Strings.Io_TitleThirdParty,
            context.Package, context.Version, context.Target.DisplayName); // FR-101e: у стороннего плагина — без версии Rhino
    }

    public string Title { get; }

    public ObservableCollection<ModeOption> Modes { get; }

    /// <summary>FR-101b: «Ставьте плагины только из источников, которым доверяете» — у стороннего плагина (не у пакета каталога).</summary>
    public bool ShowTrustWarning => _c.ThirdParty is { IsCatalog: false };

    /// <summary>Выбор режима — только когда их несколько (у пакета каталога, FR-101c, режим один).</summary>
    public bool ShowModes => Modes.Count > 1;

    /// <summary>Подсказка единственного режима — вместо списка.</summary>
    public string? SingleModeHint => Modes.Count == 1 ? Modes[0].Hint : null;

    public ObservableCollection<CustomRoot> Roots { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsRoot), nameof(Warnings), nameof(HasWarnings), nameof(ShowRuntime), nameof(IsPackageMode), nameof(ShowPassport), nameof(ShowTargets))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private ModeOption _selectedMode;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    [NotifyPropertyChangedFor(nameof(Warnings), nameof(HasWarnings))]
    private CustomRoot? _selectedRoot;

    public bool NeedsRoot => SelectedMode.Mode is not (InstallMode.Standard or InstallMode.GhLibraries);

    // ---- «В Rhino как пакет» (FR-101b) ----

    /// <summary>Режим «как пакет» для стороннего плагина: список версий Rhino.</summary>
    public bool IsPackageMode => _c.ThirdParty is not null && SelectedMode.Mode == InstallMode.Standard;

    /// <summary>Паспорт виден для архива, папки или .gha (для готового .yak — имя и версия из манифеста).</summary>
    public bool ShowPassport => IsPackageMode && _c.ThirdParty?.Passport is not null;

    public ObservableCollection<TargetCheckViewModel> TargetChecks { get; }

    /// <summary>Libraries и своя папка: одна папка на все версии Rhino.</summary>
    private bool IsShared => SelectedMode.Mode is InstallMode.GhLibraries or InstallMode.Custom;

    /// <summary>FR-101e: группа «Версии Rhino» — по ней раскладываются плагин, объекты, <c>.no&lt;N&gt;</c> и Python-модули.</summary>
    public bool ShowTargets => IsPackageMode || IsShared;

    /// <summary>FR-101d: «Пометка Windows „из интернета“ будет снята».</summary>
    public bool ShowMarkNote => _c.IsMarked;

    private bool _targetsTouched;
    private bool _applyingMode;

    partial void OnSelectedModeChanged(ModeOption value) => ApplyModeToTargets();

    /// <summary>
    /// Галочки по умолчанию: Packages — выбранная версия Rhino (FR-101b), Libraries и своя папка — все совместимые (FR-57d).
    /// После правки пользователем режим их не меняет; в Packages несовместимые версии недоступны.
    /// </summary>
    private void ApplyModeToTargets()
    {
        _applyingMode = true;
        foreach (var t in TargetChecks)
        {
            t.IsEnabled = IsShared || t.Problem is null;
            t.IsChecked = _targetsTouched ? t.IsChecked && t.IsEnabled : t.Problem is null && (IsShared || t.IsCurrent);
        }

        _applyingMode = false;
    }

    private void OnTargetCheckChanged()
    {
        _targetsTouched |= !_applyingMode;
        ConfirmCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(Warnings));
        OnPropertyChanged(nameof(HasWarnings));
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    [NotifyPropertyChangedFor(nameof(Warnings), nameof(HasWarnings))]
    private string _passportName = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand), nameof(UseBuildDateCommand))]
    [NotifyPropertyChangedFor(nameof(Warnings), nameof(HasWarnings), nameof(LowerThanInstalledText), nameof(IsLowerThanInstalled))]
    private string _passportVersion = "";

    /// <summary>
    /// FR-101b: введённая версия меньше уже установленной версии того же пакета в этой версии Rhino — «Эта версия меньше
    /// установленной (X)»; null — не меньше или сравнить нельзя.
    /// </summary>
    public string? LowerThanInstalledText =>
        _c.ThirdParty?.InstalledVersion is { } installed
        && YakUI.Core.Versioning.PackageVersion.TryParse(PassportVersion.Trim(), out var mine)
        && YakUI.Core.Versioning.PackageVersion.TryParse(installed, out var theirs)
        && mine.CompareTo(theirs) < 0
            ? string.Format(CultureInfo.CurrentCulture, Strings.Io_LowerThanInstalled, installed)
            : null;

    public bool IsLowerThanInstalled => LowerThanInstalledText is not null;

    private bool CanUseBuildDate() => _c.ThirdParty?.BuildDateVersion is { } d && d != PassportVersion.Trim();

    /// <summary>«Взять дату сборки» (FR-101b): номер по дате сборки; вручную можно ввести любой.</summary>
    [RelayCommand(CanExecute = nameof(CanUseBuildDate))]
    private void UseBuildDate()
    {
        if (_c.ThirdParty?.BuildDateVersion is { } d)
            PassportVersion = d;
    }

    [ObservableProperty]
    private string _passportDescription = "";

    /// <summary>Откуда взята версия (FR-101b).</summary>
    public string? VersionSourceText { get; }

    /// <summary>Версия файла — только подсказка.</summary>
    public string? FileVersionText { get; }

    public bool HasFileVersion => FileVersionText is not null;

    /// <summary>«Как у установленного пакета …», совпадение с пакетом каталога.</summary>
    public IReadOnlyList<string> PassportNotes { get; }

    public bool HasPassportNotes => PassportNotes.Count > 0;

    /// <summary>Открыть ссылку (задаёт приложение).</summary>
    public static Func<string, bool>? UrlOpener { get; set; }

    /// <summary>FR-30: адреса из url паспорта — каждый на своей строке; ссылка — только http(s), e-mail — текстом.</summary>
    public IReadOnlyList<YakUI.Core.Catalog.UrlPart> PassportUrlParts => YakUI.Core.Catalog.UrlParts.Split(_c.ThirdParty?.Passport?.Url);

    public bool HasPassportUrl => PassportUrlParts.Count > 0;

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void OpenPassportUrl(string? url)
    {
        if (url is not null && YakUI.Core.Catalog.UrlParts.FirstLink(url) == url)
            UrlOpener?.Invoke(url);
    }

    /// <summary>Среда по умолчанию для ссылки — среда цели по 17a.</summary>
    internal static DotNetRuntimeKind DefaultRuntime(RhinoTarget t) => t.Runtime.Runtime ?? DotNetRuntimeKind.NetFramework;

    /// <summary>Сборки и под .NET Framework, и под .NET (Core) (FR-43).</summary>
    public bool IsMultiRuntime { get; }

    /// <summary>Рекомендация стандартной установки для таких пакетов.</summary>
    public bool RecommendStandard => IsMultiRuntime && _c.StandardAllowed;

    public IReadOnlyList<RuntimeOption> RuntimeOptions { get; }

    /// <summary>Выбор среды — для своей папки у пакета с несколькими сборками.</summary>
    public bool ShowRuntime => IsMultiRuntime && SelectedMode.Mode == InstallMode.Custom;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Warnings), nameof(HasWarnings))]
    private RuntimeOption _selectedRuntime;

    /// <summary>Найденные рядом зависимости одиночного файла (13a).</summary>
    public string? DependenciesText => _c.Dependencies.Found.Count == 0 ? null
        : string.Format(CultureInfo.CurrentCulture, Strings.Io_DepsFound, string.Join(", ", _c.Dependencies.Found.Select(Path.GetFileName)));

    public bool HasDependencies => DependenciesText is not null;

    [ObservableProperty]
    private bool _includeDependencies = true;

    /// <summary>Итог: null — отмена.</summary>
    public InstallChoice? Result { get; private set; }

    public event Action? CloseRequested;

    public IReadOnlyList<string> Warnings => BuildWarnings();

    public bool HasWarnings => Warnings.Count > 0;

    internal IReadOnlyList<string> BuildWarnings()
    {
        var list = new List<string>();

        // 13a: одиночному файлу не хватает сборок — он не загрузится.
        if (_c.Dependencies.Missing.Count > 0)
            list.Add(string.Format(CultureInfo.CurrentCulture, Strings.Io_DepsMissing, string.Join(", ", _c.Dependencies.Missing)));
        if (RecommendStandard && SelectedMode.Mode != InstallMode.Standard)
            list.Add(Strings.Io_MultiRuntimeRecommend);
        if (ShowRuntime)
            list.Add(SelectedRuntime.Kind == DotNetRuntimeKind.NetFramework ? Strings.Io_RuntimeFxWarning : Strings.Io_RuntimeCoreWarning);

        // FR-101b: версия пакета должна быть номером версии; нужна хотя бы одна версия Rhino.
        if (IsPackageMode)
        {
            if (ShowPassport && !ThirdPartyPlugin.IsUsableVersion(PassportVersion))
                list.Add(Strings.Io_BadVersion);
        }

        if (ShowTargets && !TargetChecks.Any(t => t.IsChecked))
            list.Add(Strings.Io_NoTargetsChecked);

        // FR-101c: пакет каталога не как пакет — без проверки обновлений, manual.
        if (_c.ThirdParty is { IsCatalog: true } && SelectedMode.Mode is InstallMode.GhLibraries or InstallMode.Custom)
            list.Add(Strings.Io_CatalogAsManual);

        // .rhp загружает только Rhino из пакета.
        if (_c.HasRhp && SelectedMode.Mode is InstallMode.GhLibraries or InstallMode.Custom)
            list.Add(Strings.Io_RhpOnlyPackage);

        // FR-101e: сборки по версиям Rhino разделяет .no<N>, а папка UserObjects одна на все версии.
        if (IsShared && _c.HasUserObjects && TargetChecks.Any(t => !t.IsChecked))
            list.Add(Strings.Io_UserObjectsShared);

        if (SelectedMode.Mode == InstallMode.Custom)
        {
            // FR-43, 21.6: общая папка Grasshopper\Libraries.
            var others = TargetChecks.Where(t => t is { IsCurrent: false, IsChecked: true }).Select(t => t.Target).ToList();
            if (others.Count > 0)
            {
                if (_c.Tag is { } tag)
                {
                    foreach (var t in others)
                    {
                        var c = CompatibilityRules.Evaluate(tag, t.Release);
                        if (c.PlatformMismatch || c.Status == CompatibilityStatus.Incompatible)
                            list.Add(string.Format(CultureInfo.CurrentCulture, Strings.Io_GhLinkIncompatible, tag.Original, t.DisplayName,
                                tag.RhinoMajor?.ToString(CultureInfo.InvariantCulture) ?? "?"));
                    }
                }
            }

            if (_c.InStandardProfile)
                list.Add(string.Format(CultureInfo.CurrentCulture, Strings.Io_Duplicate, _c.Package, Strings.Io_InStandard));
        }
        else if (SelectedMode.Mode == InstallMode.Standard && _c.InCustomPath)
        {
            list.Add(string.Format(CultureInfo.CurrentCulture, Strings.Io_Duplicate, _c.Package, Strings.Io_InCustom));
        }

        return list;
    }

    private bool CanConfirm() => IsPackageMode
        ? TargetChecks.Any(t => t.IsChecked) && (!ShowPassport || (ThirdPartyPlugin.SafeName(PassportName) == PassportName.Trim() && PassportName.Trim().Length > 0
                                                                     && ThirdPartyPlugin.IsUsableVersion(PassportVersion)))
        : (!IsShared || TargetChecks.Any(t => t.IsChecked)) && (!NeedsRoot || SelectedRoot is not null);

    /// <summary>FR-41a: папка не найдена — понятная ошибка вместо тихого отказа.</summary>
    [ObservableProperty]
    private string? _rootError;

    /// <summary>«→ D:\plugs» для выбранной папки (FR-41a).</summary>
    public string? RootHint => SelectedRoot is { } r ? YakUI.Core.Settings.PathExpander.Hint(r.Path) : null;

    partial void OnSelectedRootChanged(CustomRoot? value)
    {
        RootError = null;
        OnPropertyChanged(nameof(RootHint));
    }

    internal static bool SamePath(string? a, string? b)
    {
        if (a is null || b is null)
            return false;
        try
        {
            return string.Equals(YakUI.Core.Settings.PathExpander.Expand(a).TrimEnd('\\'), YakUI.Core.Settings.PathExpander.Expand(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm()
    {
        string? root = null;
        if (SelectedMode.Mode != InstallMode.GhLibraries && NeedsRoot)
        {
            var (full, error) = YakUI.Core.Settings.PathExpander.ExistingDirectory(SelectedRoot!.Path);
            if (error is not null)
            {
                RootError = error;
                return;
            }

            root = full;
        }

        var passport = _c.ThirdParty?.Passport is { } p && IsPackageMode
            ? p with { Name = PassportName.Trim(), Version = PassportVersion.Trim(), Description = string.IsNullOrWhiteSpace(PassportDescription) ? null : PassportDescription.Trim() }
            : null;
        Result = new InstallChoice(SelectedMode.Mode,
            SelectedMode.Mode == InstallMode.GhLibraries ? _c.Target.GrasshopperLibrariesDirectory : root,
            ShowRuntime ? SelectedRuntime.Kind : null, IncludeDependencies)
        {
            Passport = passport,
        };
        if (IsPackageMode)
            Result = Result with { Targets = TargetChecks.Where(t => t.IsChecked).Select(t => t.Target).ToList() };
        if (IsShared)
        {
            var chosen = TargetChecks.Where(t => t.IsChecked).Select(t => t.Target).ToList();
            Result = Result with
            {
                ScriptTargets = chosen,
                SkipMajors = TargetChecks.Select(t => t.Target.Major).Distinct().Except(chosen.Select(t => t.Major)).Order().ToList(),
            };
        }

        CloseRequested?.Invoke();
    }

    [RelayCommand]
    private void Cancel()
    {
        Result = null;
        CloseRequested?.Invoke();
    }

    /// <summary>«Другая папка…» — без добавления в список настроек.</summary>
    [RelayCommand]
    private async Task PickFolder()
    {
        if (_pickFolder is null || await _pickFolder() is not { } path)
            return;
        var existing = Roots.FirstOrDefault(r => SamePath(r.Path, path));
        if (existing is null)
        {
            existing = new CustomRoot(Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } n ? n : path, path);
            Roots.Add(existing);
        }

        SelectedRoot = existing;
    }
}
