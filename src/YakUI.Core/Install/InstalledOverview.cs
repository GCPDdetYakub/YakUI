using YakUI.Core.Cli;
using System.Text;
using YakUI.Core.Archive;
using YakUI.Core.Catalog;
using YakUI.Core.Compat;
using YakUI.Core.Platform;
using YakUI.Core.Targets;
using YakUI.Core.Localization;

namespace YakUI.Core.Install;

/// <summary>Статус установленного пакета (FR-56). «Ожидает удаления» появится после решения ОВ-04.</summary>
public enum InstalledStatus
{
    Active,

    /// <summary>Rhino цели запущен, а папка версии появилась после его старта (FR-05).</summary>
    PendingRestart,

    /// <summary>Папка версии ждёт удаления: Rhino был открыт при смене версии или удалении (FR-49, FR-56).</summary>
    PendingRemoval,

    /// <summary>Активная версия не определена (нет <c>manifest.txt</c>, несколько папок версий).</summary>
    Unknown,
}

/// <summary>Строка экрана «Установленные» (FR-55, FR-56).</summary>
public sealed record InstalledItem
{
    public required RhinoTarget Target { get; init; }
    public required string Name { get; init; }
    public string? ActiveVersion { get; init; }
    public IReadOnlyList<string> InactiveVersions { get; init; } = [];
    public required InstalledScope Scope { get; init; }

    /// <summary>Папка пакета <c>…\&lt;Имя&gt;</c>.</summary>
    public required string PackageDirectory { get; init; }

    /// <summary>Папка активной версии <c>…\&lt;Имя&gt;\&lt;Версия&gt;</c>, если она есть.</summary>
    public string? VersionDirectory { get; init; }

    public YakManifest? Manifest { get; init; }
    public PackageContentKind ContentKind { get; init; }
    public InstalledStatus Status { get; init; }
    public bool ManifestTxtMissing { get; init; }

    /// <summary>Версия по <c>yak list</c>; null — yak её не показал или недоступен.</summary>
    public string? YakListVersion { get; init; }

    /// <summary>Расхождение профиля и <c>yak list</c> (FR-55: подсвечивается).</summary>
    public DiscrepancyKind? Discrepancy { get; init; }

    public bool IsReadOnly => Scope == InstalledScope.AllUsersReadOnly;

    /// <summary>Запись реестра для установок по пользовательскому пути (FR-46).</summary>
    public InstallRecord? CustomRecord { get; init; }

    /// <summary>FR-47: тот же пакет стоит и в профиле, и по пользовательскому пути для этой цели.</summary>
    public bool IsDuplicate { get; init; }

    /// <summary>Пакет в профиле, поставленный из стороннего файла: «собран из архива» или импорт <c>.yak</c> (FR-55a, FR-101b).</summary>
    public InstallRecord? ThirdPartyRecord { get; init; }

    /// <summary>
    /// Группа «Сторонние» (FR-55a): импорт, архивы, «собран из архива», Libraries, своя папка — без проверки обновлений.
    /// </summary>
    public bool IsThirdParty => CustomRecord is not null || ThirdPartyRecord is not null || Loose is not null;

    /// <summary>Плагин в Libraries / UserObjects, поставленный не через YakUI (FR-57).</summary>
    public LoosePlugin? Loose { get; init; }

    /// <summary>FR-57: тот же <c>.gha</c> есть ещё в одном месте — «загружается дважды».</summary>
    public bool LoadsTwice { get; init; }

    /// <summary>0.4.16 (FR-57c): группы объектов, привязанные к установке YakUI в Libraries / своей папке (части колоды).</summary>
    public IReadOnlyList<LoosePlugin> BoundGroups { get; init; } = [];

    /// <summary>Части колоды: группы объектов строки manual или установки YakUI.</summary>
    public IReadOnlyList<LoosePlugin> Groups => Loose?.Groups is { Count: > 0 } g ? g : BoundGroups;

    /// <summary>
    /// 0.4.18: «.NET 7» / «.NET Framework» — сборки плагина только под старую среду, а Rhino цели на .NET 10; null — нет.
    /// </summary>
    public string? BuiltForOldRuntime { get; init; }

    /// <summary>Отметить плагины, собранные только под старую среду .NET (<see cref="PluginRuntime"/>).</summary>
    public static IReadOnlyList<InstalledItem> MarkRuntime(IReadOnlyList<InstalledItem> items) => items.Select(i =>
        PluginRuntime.BuiltForOld(RuntimesOf(i), i.Target.Runtime) is { } old ? i with { BuiltForOldRuntime = old } : i).ToList();

    private static IReadOnlyList<string?> RuntimesOf(InstalledItem i)
    {
        if (i.Loose is { } loose)
            return PluginRuntime.Of(loose.LinkTarget ?? (Directory.Exists(loose.Location) ? loose.Location : Path.GetDirectoryName(loose.Location) ?? loose.Location), loose.Files);
        if (i.VersionDirectory is not { } dir || i.Scope == InstalledScope.Unpacked || !Directory.Exists(dir))
            return [];
        try
        {
            return PluginRuntime.Of(dir, Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>0.4.19 (FR-57g): <c>.gha</c> в Libraries, которые отключаются файлом <c>.no&lt;N&gt;</c>; пусто — не отсюда.</summary>
    public IReadOnlyList<string> SwitchFiles { get; init; } = [];

    /// <summary>Установленные версии Rhino (номера) — для «Только в Rhino 7».</summary>
    public IReadOnlyList<int> AllMajors { get; init; } = [];

    /// <summary>Версии Rhino, в которых плагин отключён.</summary>
    public IReadOnlyList<int> DisabledIn { get; init; } = [];

    /// <summary>Версии Rhino, установленные после выбора версий для плагина: они его загрузят.</summary>
    public IReadOnlyList<int> NewMajors { get; init; } = [];

    /// <summary>0.4.19 (FR-57f): часть пакета для Grasshopper 2.</summary>
    public Gh2State Grasshopper2 { get; init; }

    /// <summary>0.4.22 (FR-101d): сборки плагина с пометкой Windows «из интернета» — Rhino 7 их не загружает.</summary>
    public IReadOnlyList<string> MarkedFiles { get; init; } = [];

    /// <summary>Отметить плагины с заблокированными Windows сборками.</summary>
    public static IReadOnlyList<InstalledItem> MarkBlocked(IReadOnlyList<InstalledItem> items, YakUI.Core.Platform.IMarkOfTheWeb motw) => items.Select(i =>
        i.Scope != InstalledScope.Unpacked && FilesOf(i).Where(IsAssembly).Where(motw.Has).ToList() is { Count: > 0 } marked ? i with { MarkedFiles = marked } : i).ToList();

    private static bool IsAssembly(string f) => Path.GetExtension(f).ToLowerInvariant() is ".gha" or ".rhp" or ".dll" or ".ghpy";

    /// <summary>Все файлы плагина на диске: папка версии, папка в Libraries или по ссылке, копии из реестра.</summary>
    public static IReadOnlyList<string> FilesOf(InstalledItem i)
    {
        IEnumerable<string> files = i.Loose?.Files ?? i.CustomRecord?.Links ?? [];
        var dir = i.Loose is { } l ? (l.Kind is LooseKind.Libraries or LooseKind.Link ? l.LinkTarget ?? l.Location : null) : i.CustomRecord?.Path ?? i.VersionDirectory;
        try
        {
            if (dir is not null && Directory.Exists(dir))
                files = files.Concat(Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories));
            return files.Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Ключ плагина в Libraries: папка установки YakUI или место на диске.</summary>
    public string PackageKey => CustomRecord?.Path ?? Loose?.Location ?? PackageDirectory;

    /// <summary>0.4.19: отключения по версиям Rhino и часть для Grasshopper 2.</summary>
    public static IReadOnlyList<InstalledItem> MarkSwitches(IReadOnlyList<InstalledItem> items, IEnumerable<int> majors, IReadOnlyDictionary<string, List<int>>? known)
    {
        var all = majors.Distinct().Order().ToList();
        return items.Select(i =>
        {
            if (i.Scope == InstalledScope.User)
            {
                var gh2 = Gh2Part.In(i.Name, i.VersionDirectory);
                return gh2.Count == 0 ? i : i with { Grasshopper2 = gh2.All(Gh2Part.IsOff) ? Gh2State.Off : Gh2State.On };
            }

            if (i.Loose is not { Kind: LooseKind.Libraries or LooseKind.Link } && i.CustomRecord is not { Mode: InstallMode.GhLibraries or InstallMode.Custom })
                return i;
            var gha = GhaFilesOf(i).ToList();
            if (gha.Count == 0)
                return i;
            var disabled = all.Where(m => GhNoLoad.IsDisabled(gha, m)).ToList();
            var added = known?.FirstOrDefault(k => k.Key.Equals(i.PackageKey, StringComparison.OrdinalIgnoreCase)).Value is { } then
                ? all.Except(then).Except(disabled).ToList() : [];
            return i with { SwitchFiles = gha, AllMajors = all, DisabledIn = disabled, NewMajors = added };
        }).ToList();
    }

    /// <summary><c>.gha</c>, которые Rhino этой цели загружает (без отключённых файлом <c>.no&lt;N&gt;</c>).</summary>
    public static IEnumerable<string> ActiveGhaOf(InstalledItem i) =>
        i.Scope == InstalledScope.User ? GhaFilesOf(i) : GhaFilesOf(i).Where(f => !GhNoLoad.IsDisabled(f, i.Target.Major));

    /// <summary>FR-57d: модули Python плагина в <c>scripts</c> (по реестру установки и по импорту объектов).</summary>
    public IReadOnlyList<string> PythonModules { get; init; } = [];

    /// <summary>FR-57d: модули, которые импортируют объекты плагина, но их нет ни в одной папке поиска.</summary>
    public IReadOnlyList<string> MissingPythonModules { get; init; } = [];

    /// <summary>Теги места установки (FR-55c): <c>package · R8</c>, <c>local package · R7</c>, <c>manual · Libraries</c>…</summary>
    public IReadOnlyList<PlaceTag> Places { get; init; } = [];

    /// <summary>FR-57b: файлы плагина, отключённые RIR_PluginManager (записи журнала).</summary>
    public IReadOnlyList<RirEntry> RirEntries { get; init; } = [];

    /// <summary>FR-57b: запись от живого процесса Revit — изменения этого плагина запрещены.</summary>
    public RirEntry? RirBlockedBy { get; init; }

    /// <summary>Папки и файлы плагина — для поиска записей журнала RIR.</summary>
    public IEnumerable<string> OwnPaths
    {
        get
        {
            if (Loose is { } l)
                return [l.Location, .. l.Files, .. l.LinkTarget is { } t ? new[] { t } : []];
            if (CustomRecord is { } c)
                return [c.Path, .. c.Links];
            return VersionDirectory is { } v ? [v] : [PackageDirectory];
        }
    }

    /// <summary>
    /// FR-57b: записи журнала RIR для файлов плагина и тег <c>disabled · Revit &lt;год&gt;</c>; запись от живого процесса
    /// на этом компьютере — запрет изменений.
    /// </summary>
    public static IReadOnlyList<InstalledItem> MarkRir(IReadOnlyList<InstalledItem> items, RirJournal journal, Func<RirEntry, bool> isAlive)
    {
        if (journal.Entries.Count == 0)
            return items;
        return items.Select(i =>
        {
            var entries = i.OwnPaths.SelectMany(journal.Under).Distinct().ToList();
            if (entries.Count == 0)
                return i;
            var tags = entries.Select(RirJournal.Tag).Distinct(StringComparer.OrdinalIgnoreCase).Select(t => new PlaceTag(t));
            return i with
            {
                RirEntries = entries,
                RirBlockedBy = entries.FirstOrDefault(isAlive),
                Places = [.. i.Places, .. tags],
            };
        }).ToList();
    }

    /// <summary>
    /// Grasshopper Libraries и своя папка (через общую <c>.ghlink</c>) действуют во всех версиях Rhino: строка видна при
    /// любой выбранной версии с пометкой «все версии Rhino» (FR-55a).
    /// </summary>
    public bool AllRhino => CustomRecord?.Mode is InstallMode.GhLibraries or InstallMode.Custom || Loose is not null;

    /// <summary>Исходный файл стороннего плагина (FR-102); null — нет.</summary>
    public string? SourceFile => CustomRecord?.SourceFile ?? ThirdPartyRecord?.SourceFile;

    /// <summary>Строка плагина вне реестра YakUI (FR-57): Libraries, ссылка .ghlink, UserObjects.</summary>
    public static InstalledItem FromLoose(RhinoTarget target, LoosePlugin p) => new()
    {
        Target = target,
        Name = p.Name,
        ActiveVersion = p.Version,
        Scope = InstalledScope.Custom,
        PackageDirectory = p.LinkTarget ?? (Directory.Exists(p.Location) ? p.Location : Path.GetDirectoryName(p.Location) ?? p.Location),
        VersionDirectory = p.LinkTarget ?? (Directory.Exists(p.Location) ? p.Location : null),
        ContentKind = Archive.PackageContentKind.Grasshopper,
        Status = InstalledStatus.Active,
        Loose = p,
    };

    /// <summary>
    /// FR-57: <c>.gha</c> с одним именем (без учёта регистра) в нескольких строках — пакет и Libraries, дважды в Libraries,
    /// ссылка и копия — у всех этих строк пометка «загружается дважды».
    /// </summary>
    public static IReadOnlyList<InstalledItem> MarkLoadsTwice(IReadOnlyList<InstalledItem> items, Func<string, IReadOnlyList<string>>? keysOf = null)
    {
        // FR-57c: тот же плагин — по имени файла .gha, по GH_AssemblyInfo.Id и по совпадающим GUID компонентов.
        keysOf ??= GhIdentity.SameGhaKeys;
        var names = items.Select(i => (Item: i, Gha: ActiveGhaOf(i).SelectMany(keysOf).ToHashSet(StringComparer.OrdinalIgnoreCase))).ToList();
        var counts = names.SelectMany(n => n.Gha).GroupBy(g => g, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
            .Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return names.Select(n => n.Gha.Overlaps(counts) ? n.Item with { LoadsTwice = true } : n.Item).ToList();
    }

    private static IEnumerable<string> GhaFilesOf(InstalledItem i)
    {
        if (i.Loose is { } loose)
            return loose.Files.Where(ThirdPartyPlugin.IsGha);
        var dir = i.VersionDirectory;
        if (dir is null || !Directory.Exists(dir) || i.Scope == InstalledScope.Unpacked)
            return [];
        try
        {
            return Directory.EnumerateFiles(dir, "*.gha", SearchOption.AllDirectories).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Строка установки по пользовательскому пути из реестра (FR-46).</summary>
    public static InstalledItem FromCustom(RhinoTarget target, InstallRecord r) => new()
    {
        Target = target,
        Name = r.Name,
        ActiveVersion = r.Version,
        Scope = r.Mode == InstallMode.Unpack ? InstalledScope.Unpacked : InstalledScope.Custom,
        PackageDirectory = Path.GetDirectoryName(r.Path) ?? r.Path,
        VersionDirectory = r.Path,
        ContentKind = Directory.Exists(r.Path) ? Archive.PackageContentKindDetector.Detect(r.Path) : Archive.PackageContentKind.None,
        Status = Directory.Exists(r.Path) ? InstalledStatus.Active : InstalledStatus.Unknown,
        CustomRecord = r,
    };
}

/// <summary>0.4.19 (FR-57f): часть пакета для Grasshopper 2 — нет, включена, отключена (<c>.rhp.off</c>).</summary>
public enum Gh2State
{
    None,
    On,
    Off,
}

/// <summary>Сводка по одной цели: строки, состояние yak list, запущенные процессы Rhino.</summary>
public sealed record InstalledOverview(
    RhinoTarget Target,
    IReadOnlyList<InstalledItem> Items,
    string? YakListProblem,
    IReadOnlyList<RunningRhino> Running)
{
    /// <summary>FR-57b: «запущен Revit — RIR может отключать плагины» (Revit без Rhino или не читаемый); null — нет.</summary>
    public string? HostWarning { get; init; }
}

/// <summary>Наличие и версия пакета в каталоге для цели (FR-56: «доступно обновление → X», FR-58: «показать в каталоге»).</summary>
public sealed record CatalogMatch(bool InCatalog, string? UpdateTo);

/// <summary>
/// Экран «Установленные» (FR-55…FR-58, FR-05): профиль пользователя и профиль «для всех» (только чтение),
/// <c>yak list</c> yak-а цели с расхождениями, данные из <c>manifest.yml</c> активной версии, тип содержимого по файлам,
/// статус «ожидает перезапуска», если Rhino цели запущен.
/// </summary>
public sealed class InstalledOverviewService
{
    private readonly IFileSystem _fs;
    private readonly InstalledPackagesService _installed;
    private readonly IRhinoProcessProbe _processes;
    private readonly Func<IReadOnlyList<PendingRemoval>> _pending;

    /// <param name="pending">Отложенные удаления (FR-49); null — нет.</param>
    public InstalledOverviewService(IFileSystem fs, InstalledPackagesService installed, IRhinoProcessProbe processes, Func<IReadOnlyList<PendingRemoval>>? pending = null)
    {
        _fs = fs;
        _installed = installed;
        _processes = processes;
        _pending = pending ?? (() => []);
    }

    public async Task<InstalledOverview> GetAsync(RhinoTarget target, CancellationToken ct = default) =>
        Build(await _installed.GetAsync(target, ct).ConfigureAwait(false));

    /// <summary>0.4.17: список из папок — сразу, без <c>yak list</c>; сверка — <see cref="MergeYakAsync"/>.</summary>
    public InstalledOverview GetFolders(RhinoTarget target) => Build(_installed.Folders(target));

    /// <summary>
    /// Подмешать <c>yak list</c> в готовый список (FR-55): версии yak, расхождения и строки «есть в yak list, нет в профиле».
    /// Отличий нет — возвращается тот же объект (список на экране не перерисовывается).
    /// </summary>
    public async Task<InstalledOverview> MergeYakAsync(InstalledOverview overview, TimeSpan timeout, CancellationToken ct)
    {
        var (_, list, problem) = await _installed.ListAsync(overview.Target, timeout, ct).ConfigureAwait(false);
        return Merge(overview, list, problem);
    }

    internal static InstalledOverview Merge(InstalledOverview overview, YakListResult? list, string? problem)
    {
        if (list is null)
            return problem == overview.YakListProblem ? overview : overview with { YakListProblem = problem };

        static bool InProfile(InstalledItem i) => i.Scope == InstalledScope.User && i.CustomRecord is null && i.Loose is null;
        // Прежняя версия, ожидающая удаления, рядом с новой с yak list не сверяется.
        var profile = overview.Items.Where(InProfile).GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.FirstOrDefault(i => i.Status != InstalledStatus.PendingRemoval) ?? g.First()).ToList();
        var found = InstalledPackagesService.Compare(profile.Select(i => new ProfilePackage(i.Name, i.PackageDirectory, i.ActiveVersion, [], i.ManifestTxtMissing) { YakName = i.Manifest?.Name }).ToList(), list);
        if (found.Count == 0)
            return overview;
        var byName = found.GroupBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var items = overview.Items.Select(i => profile.Contains(i) && byName.TryGetValue(i.Name, out var d)
            ? i with { YakListVersion = d.YakVersion, Discrepancy = d.Kind }
            : i).ToList();
        items.AddRange(found.Where(d => d.Kind == DiscrepancyKind.MissingInProfile).Select(d => OnlyInYak(overview.Target, d)));
        return overview with { Items = items.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList(), YakListProblem = problem };
    }

    private static InstalledItem OnlyInYak(RhinoTarget target, Discrepancy d) => new()
    {
        Target = target,
        Name = d.Name,
        ActiveVersion = d.YakVersion,
        Scope = InstalledScope.User,
        PackageDirectory = Path.Combine(target.UserPackagesDirectory, d.Name),
        Status = InstalledStatus.Unknown,
        YakListVersion = d.YakVersion,
        Discrepancy = DiscrepancyKind.MissingInProfile,
    };

    private InstalledOverview Build(InstalledReport report)
    {
        var target = report.Target;
        var running = _processes.FindRunning(target.InstallPath);
        var startedAt = running.Count == 0 ? (DateTimeOffset?)null : running.Min(r => r.StartTime);

        var yakByName = (report.YakList?.Packages ?? [])
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Version, StringComparer.OrdinalIgnoreCase);
        var discrepancies = report.Discrepancies.ToDictionary(d => d.Name, d => d.Kind, StringComparer.OrdinalIgnoreCase);

        var items = new List<InstalledItem>();
        items.AddRange(report.UserPackages.Select(p => Build(target, p, InstalledScope.User, startedAt, yakByName, discrepancies)));
        items.AddRange(report.AllUsersPackages.Select(p => Build(target, p, InstalledScope.AllUsersReadOnly, startedAt, null, null)));

        // Есть в yak list, но нет в профиле — тоже строка, чтобы расхождение было видно (FR-55).
        foreach (var d in report.Discrepancies.Where(d => d.Kind == DiscrepancyKind.MissingInProfile))
            items.Add(OnlyInYak(target, d));

        // FR-56: отложенные удаления этой цели — строкой «ожидает удаления» (папка ещё на диске).
        foreach (var r in _pending().Where(r => SamePath(r.InstallPath, target.InstallPath) && _fs.DirectoryExists(r.Path)))
        {
            var i = items.FindIndex(x => string.Equals(x.Name, r.Package, StringComparison.OrdinalIgnoreCase)
                                         && x.ActiveVersion == r.Version && x.Scope == InstalledScope.User);
            if (i >= 0)
            {
                items[i] = items[i] with { Status = InstalledStatus.PendingRemoval };
                continue;
            }

            items.Add(new InstalledItem
            {
                Target = target,
                Name = r.Package,
                ActiveVersion = r.Version,
                Scope = InstalledScope.User,
                PackageDirectory = Path.GetDirectoryName(r.Path) ?? r.Path,
                VersionDirectory = r.Path,
                ContentKind = ContentKindOf(_fs.EnumerateFilesRecursive(r.Path)),
                Status = InstalledStatus.PendingRemoval,
            });
        }

        return new InstalledOverview(target, items.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList(), report.YakListProblem, running);
    }

    private InstalledItem Build(
        RhinoTarget target,
        ProfilePackage p,
        InstalledScope scope,
        DateTimeOffset? rhinoStartedAt,
        IReadOnlyDictionary<string, string>? yakByName,
        IReadOnlyDictionary<string, DiscrepancyKind>? discrepancies)
    {
        var versionDir = p.ActiveVersion is { } v && _fs.DirectoryExists(Path.Combine(p.Directory, v)) ? Path.Combine(p.Directory, v) : null;

        YakManifest? manifest = null;
        var kind = PackageContentKind.None;
        var status = p.ActiveVersion is null ? InstalledStatus.Unknown : InstalledStatus.Active;
        if (versionDir is not null)
        {
            var manifestPath = Path.Combine(versionDir, "manifest.yml");
            if (_fs.FileExists(manifestPath))
            {
                try
                {
                    manifest = YakManifest.Parse(_fs.ReadAllText(manifestPath).TrimStart('﻿'));
                }
                catch (InvalidDataException)
                {
                    // повреждённый манифест — показываем без него
                }
            }

            kind = ContentKindOf(_fs.EnumerateFilesRecursive(versionDir));

            if (rhinoStartedAt is { } started && _fs.GetCreationTime(versionDir) is { } created && created > started)
                status = InstalledStatus.PendingRestart;
        }

        string? yakVersion = null;
        if (yakByName?.TryGetValue(p.Name, out yakVersion) == false && p.YakName is { } yakName)
            yakByName.TryGetValue(yakName, out yakVersion);
        DiscrepancyKind? discrepancy = discrepancies is not null && discrepancies.TryGetValue(p.Name, out var d) ? d : null;

        return new InstalledItem
        {
            Target = target,
            Name = p.Name,
            ActiveVersion = p.ActiveVersion,
            InactiveVersions = p.InactiveVersions.ToList(),
            Scope = scope,
            PackageDirectory = p.Directory,
            VersionDirectory = versionDir,
            Manifest = manifest,
            ContentKind = kind,
            Status = status,
            ManifestTxtMissing = p.ManifestTxtMissing,
            YakListVersion = yakVersion,
            Discrepancy = discrepancy,
        };
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    internal static PackageContentKind ContentKindOf(IEnumerable<string> files)
    {
        var rhp = false;
        var gh = false;
        foreach (var f in files)
        {
            rhp |= f.EndsWith(".rhp", StringComparison.OrdinalIgnoreCase);
            gh |= f.EndsWith(".gha", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".ghpy", StringComparison.OrdinalIgnoreCase)
                  || f.EndsWith(".ghuser", StringComparison.OrdinalIgnoreCase);
            if (rhp && gh)
                break;
        }

        return (rhp, gh) switch
        {
            (true, true) => PackageContentKind.Mixed,
            (true, false) => PackageContentKind.Rhino,
            (false, true) => PackageContentKind.Grasshopper,
            _ => PackageContentKind.None,
        };
    }

    /// <summary>
    /// Пакет в каталоге и обновление для цели: «версия для цели» (самая новая совместимая) новее установленной.
    /// Пакеты, которых нет в каталоге, и цели без фильтра получают только признак наличия.
    /// </summary>
    public static CatalogMatch MatchCatalog(CatalogSnapshot snapshot, string name, string? installedVersion, RhinoRelease? target, YakUI.Core.Archive.FileCompat? files = null)
    {
        if (!snapshot.ByName.TryGetValue(name, out var package))
            return new CatalogMatch(false, null);

        // Имя в профиле и в каталоге может отличаться регистром.
        var installed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (installedVersion is not null)
            installed[package.Name] = installedVersion;
        var entry = CatalogQuery.Evaluate(package, new CatalogFilter
        {
            Target = target,
            Files = files,
            Statuses = Enum.GetValues<CompatibilityStatus>().ToHashSet(),
        }, installed);

        return new CatalogMatch(true, entry is { HasUpdate: true } ? entry.TargetVersion : null);
    }

    /// <summary>Подсказка: из чего собран статус (для всплывающей подсказки строки).</summary>
    public static string Describe(InstalledItem item)
    {
        var sb = new StringBuilder();
        sb.Append(item.VersionDirectory ?? item.PackageDirectory);
        if (item.InactiveVersions.Count > 0)
            sb.Append(L.T("InstalledOverview.80", $"\nнеактивные версии: ")).Append(string.Join(", ", item.InactiveVersions));
        if (item.ManifestTxtMissing)
            sb.Append(L.T("InstalledOverview.79", $"\nнет manifest.txt"));
        return sb.ToString();
    }
}
