using YakUI.Core.Logging;
using YakUI.Core.Platform;
using YakUI.Core.Targets;
using YakUI.Core.Localization;

namespace YakUI.Core.Install;

/// <summary>Что ставить по пользовательскому пути: файл <c>.yak</c> или уже собранная папка версии (импорт, FR-101).</summary>
public sealed record CustomInstallRequest(
    RhinoTarget Target,
    string Root,
    string PackageName,
    string Version,
    InstallMode Mode,
    string? YakFile = null,
    string? PreparedDirectory = null,
    string? Sha256 = null,
    InstallSource Source = InstallSource.Catalog,
    string? SourceFile = null,
    YakUI.Core.Compat.DotNetRuntimeKind? Runtime = null,
    bool OverwriteScripts = false,
    IReadOnlyList<RhinoTarget>? ScriptTargets = null)
{
    /// <summary>0.4.19 (FR-57g, п. 3): версии Rhino, которые не должны загружать плагин из Libraries, — файлы <c>.no&lt;N&gt;</c>.</summary>
    public IReadOnlyList<int> SkipMajors { get; init; } = [];

    /// <summary>FR-57d: Libraries и своя папка общие для всех Rhino — модули Python в scripts всех установленных версий.</summary>
    public IReadOnlyList<RhinoTarget> ScriptsFor => ScriptTargets is { Count: > 0 } all ? all : [Target];
}

public sealed record CustomInstallResult(
    string Name,
    string Version,
    string VersionDirectory,
    InstallMode Mode,
    string? GhLink,
    IReadOnlyList<string> RhinoPlugins,
    IReadOnlyList<string> UserObjects,
    IReadOnlyList<string> Warnings);

public sealed record CustomUninstallResult(string Name, IReadOnlyList<string> Versions, IReadOnlyList<string> RemovedLinks);

/// <summary>
/// Пользовательский путь (7.1, FR-40…FR-47): только встроенный установщик, раскладка <c>&lt;Root&gt;/&lt;Name&gt;/&lt;Version&gt;/</c>,
/// содержимое как есть (FR-42). Регистрация: Grasshopper — <c>.ghlink</c> на папку или подпапку среды цели (FR-43, 21.6);
/// <c>.rhp</c> — только распаковка и инструкция (FR-44, регистрация — 1.1); <c>.ghuser</c> — копии в UserObjects.
/// «Только распаковать» — без регистрации (FR-45). Всё созданное записывается в реестр (FR-46) и удаляется только оно.
/// С распакованных <c>.gha</c>/<c>.rhp</c>/<c>.dll</c> снимается Mark-of-the-Web (FR-103).
/// </summary>
public sealed class CustomInstaller
{
    /// <summary>FR-57d: копии модулей в scripts каждой версии Rhino запроса (одна папка — один раз); все пути — в реестр.</summary>
    private List<string> CopyScripts(CustomInstallRequest r, IReadOnlyList<string> modules, List<string> warnings)
    {
        var ours = OurLinks();
        return r.ScriptsFor.DistinctBy(t => PythonModules.ScriptsDirectory(t), StringComparer.OrdinalIgnoreCase)
            .SelectMany(t => PythonModules.Copy(t, modules, ours, r.OverwriteScripts, warnings, _motw)).ToList();
    }

    private readonly InstallRegistry _registry;
    private readonly IRhinoProcessProbe _processes;
    private readonly IMarkOfTheWeb _motw;
    private readonly PendingRemovals? _pending;
    private readonly OperationJournal? _journal;
    private readonly TimeProvider _time;
    private readonly Func<IEnumerable<string>>? _rhinoInstallPaths;

    /// <summary>
    /// FR-57b: копию ссылки <c>X.ghlink.off</c> держит живой процесс Revit (по журналу RIR_PluginManager); null — никто не держит.
    /// Возвращает описание для сообщения («Revit 2025»).
    /// </summary>
    public Func<string, string?>? OffHeldBy { get; init; }

    public CustomInstaller(InstallRegistry registry, IRhinoProcessProbe processes, IMarkOfTheWeb motw, PendingRemovals? pending = null,
        OperationJournal? journal = null, TimeProvider? time = null, Func<IEnumerable<string>>? rhinoInstallPaths = null)
    {
        _rhinoInstallPaths = rhinoInstallPaths;
        _registry = registry;
        _processes = processes;
        _motw = motw;
        _pending = pending;
        _journal = journal;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// Какой-либо Rhino может держать файлы: ссылка .ghlink общая для всех версий Rhino (21.6), поэтому проверяются все
    /// установленные; Windows даёт переименовать папку с загруженной сборкой, но не удалить файл.
    /// </summary>
    private string? RunningRhino(RhinoTarget target)
    {
        foreach (var path in (_rhinoInstallPaths?.Invoke() ?? []).Append(target.InstallPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (_processes.FindRunning(path).Count > 0)
                return path;
        }

        return null;
    }

    /// <summary>Среда для выбора подпапки: явно выбранная пользователем или среда цели по 17a.</summary>
    public static YakUI.Core.Compat.TargetRuntime RuntimeFor(RhinoTarget target, YakUI.Core.Compat.DotNetRuntimeKind? chosen) => chosen switch
    {
        YakUI.Core.Compat.DotNetRuntimeKind.NetFramework when target.Runtime.Runtime != YakUI.Core.Compat.DotNetRuntimeKind.NetFramework =>
            new YakUI.Core.Compat.TargetRuntime(YakUI.Core.Compat.DotNetRuntimeKind.NetFramework, "4.8", false, true),
        _ => target.Runtime,
    };

    /// <summary>Папка пользовательских объектов Grasshopper рядом с Libraries.</summary>
    public static string UserObjectsDirectory(RhinoTarget t) =>
        Path.Combine(Path.GetDirectoryName(t.GrasshopperLibrariesDirectory.TrimEnd('\\', '/'))!, "UserObjects");

    public CustomInstallResult Install(CustomInstallRequest r)
    {
        using var rir = RirLock.Enter(); // FR-57b
        if (r.Mode == InstallMode.Standard)
            throw new ArgumentException(L.T("CustomInstaller.69", $"Стандартный режим — StandardInstaller."), nameof(r));
        if (r.Mode == InstallMode.GhLibraries)
            return InstallToLibraries(r);
        Directory.CreateDirectory(r.Root);
        try
        {
            return InstallToFolder(r);
        }
        finally
        {
            // Распакованный источник общей раскладки больше не нужен (при ошибке — тоже).
            if (_sharedSource is { } src)
                BuiltInInstaller.DeleteQuietly(src);
            _sharedSource = null;
        }
    }

    private CustomInstallResult InstallToFolder(CustomInstallRequest r)
    {

        // 1. Папка версии (атомарно; та же версия заменяется, другие не трогаются — BuiltInInstaller).
        //    «Своя папка» (FR-101a): раскладка как в Libraries — только net48 из подпапок сред, .ghuser — в UserObjects,
        //    .py — в scripts, остальное как есть. «Только распаковать» — содержимое как есть.
        BuiltInResult placed;
        var warnings = new List<string>();
        PluginLayoutPlan? layout = null;
        if (r.Mode == InstallMode.Custom)
        {
            var (plan, temp) = PrepareShared(r);
            layout = plan;
            warnings.AddRange(plan.Warnings);
            placed = PlaceDirectory(temp, r.Root, r.PackageName, r.Version);
        }
        else if (r.YakFile is not null)
        {
            placed = BuiltInInstaller.Install(r.YakFile, r.Root, expectedName: r.PackageName, expectedVersion: r.Version);
        }
        else
        {
            placed = PlaceDirectory(r.PreparedDirectory ?? throw new ArgumentException(L.T("CustomInstaller.68", $"Нет ни файла .yak, ни папки."), nameof(r)), r.Root, r.PackageName, r.Version);
        }

        var dir = placed.VersionDirectory;
        var links = new List<string>();
        string? ghlink = null;

        // 2. Mark-of-the-Web — со всех файлов (FR-103).
        Unblock(dir, $"{placed.Name} {placed.Version}");

        var rhp = Directory.EnumerateFiles(dir, "*.rhp", SearchOption.AllDirectories).ToList();
        var userObjects = new List<string>();

        if (r.Mode == InstallMode.Custom && layout is not null)
        {
            // 3. Grasshopper: ссылка на папку версии (из подпапок сред — только net48, разложена в корень, FR-101a).
            if (GhLinks.HasAnyGh(dir))
            {
                var folder = dir; // подпапка среды уже разложена в корень папки версии (FR-101a)
                // Ссылка общая для всех версий Rhino (21.6): «своя» — если её создал YakUI для любой цели.
                var linkPath = GhLinks.LinkPath(r.Target.GrasshopperLibrariesDirectory, placed.Name);
                var ours = _registry.Custom().Any(x => x.Links.Contains(linkPath, StringComparer.OrdinalIgnoreCase));
                ghlink = GhLinks.Write(r.Target.GrasshopperLibrariesDirectory, placed.Name, folder, ours);
                links.Add(ghlink);
            }

            // 4. Пользовательские объекты — копии в UserObjects\<Имя>\; модули Python — в scripts (FR-57d).
            userObjects.AddRange(CopyUserObjects(r.Target, placed.Name, layout.UserObjects, warnings));
            links.AddRange(userObjects);
            links.AddRange(CopyScripts(r, layout.PythonModules, warnings));
            links.AddRange(SkipIn(r, dir)); // 0.4.22: версии Rhino без галочки — и для своей папки (.ghlink)

            if (rhp.Count > 0)
                warnings.Add(L.T("CustomInstaller.65", $"Rhino-плагины (.rhp) распакованы, но не зарегистрированы (FR-44): перетащите .rhp в окно Rhino или PluginManager → Install."));
        }

        // 5. Реестр (FR-46); прежние записи этой версии заменяются.
        _registry.Add(new InstallRecord(0, StandardInstaller.TargetKey(r.Target), placed.Name, placed.Version, dir, InstallMethod.BuiltIn, r.Sha256, _time.GetUtcNow())
        {
            Mode = r.Mode,
            Root = r.Root,
            Links = links,
            Source = r.Source,
            SourceFile = r.SourceFile,
        });
        _journal?.Write("install", $"{placed.Name} {placed.Version} → {r.Root} (Rhino {r.Target.Major})", r.Mode == InstallMode.Unpack ? "unpack" : "custom",
            details: new { dir, links, rhp, r.Source, r.SourceFile, warnings });
        return new CustomInstallResult(placed.Name, placed.Version, dir, r.Mode, ghlink, rhp, userObjects, warnings);
    }


    /// <summary>
    /// Смена версии по пользовательскому пути (FR-49): новая версия ставится рядом, ссылка переводится на неё, прежняя папка
    /// удаляется (при открытом Rhino — отложенно). При ошибке установки ссылка и прежняя версия остаются.
    /// </summary>
    public CustomInstallResult ChangeVersion(InstallRecord current, CustomInstallRequest next)
    {
        var result = Install(next);
        if (BuiltInInstaller.SameVersion(current.Version, result.Version))
            return result;

        var warnings = new List<string>(result.Warnings);
        // Ссылки прежней версии, которые не переписаны новой (например, UserObjects другого состава).
        var kept = _registry.Custom().Where(o => o.Id != current.Id).SelectMany(o => o.Links).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var link in current.Links.Where(l => !kept.Contains(l) && !result.UserObjects.Contains(l, StringComparer.OrdinalIgnoreCase) && !string.Equals(l, result.GhLink, StringComparison.OrdinalIgnoreCase)))
            TryDeleteFile(link);

        // Папка прежней версии нужна другой версии Rhino — не трогается (общая папка версии, 21.6).
        var sharedOld = _registry.Custom().Any(o => o.Id != current.Id && string.Equals(o.Path, current.Path, StringComparison.OrdinalIgnoreCase));
        if (sharedOld)
        {
            warnings.Add(L.T("CustomInstaller.64", $"Папка версии {current.Version} используется для другой версии Rhino — оставлена."));
        }
        else if (RunningRhino(next.Target) is { } runningPath && _pending is not null)
        {
            _pending.Add(current.Path, runningPath, current.Name, current.Version);
            warnings.Add(VersionChanger.OldFolderLater(current.Version));
        }
        else if (!TryRemoveDirectory(current.Path, current.Root ?? next.Root))
        {
            warnings.Add(L.T("CustomInstaller.62", $"Папку прежней версии {current.Version} удалить не удалось; она оставлена."));
        }

        _registry.Remove(current.Id);
        return result with { Warnings = warnings };
    }

    /// <summary>
    /// Копии <c>.ghuser</c> в <c>UserObjects\&lt;Имя&gt;\</c> (FR-42, FR-101a); чужие файлы с тем же именем (нет в реестре
    /// YakUI) не перезаписываются — предупреждение. Метка Mark-of-the-Web с копий снимается (FR-103).
    /// </summary>
    private List<string> CopyUserObjects(RhinoTarget target, string name, IReadOnlyList<string> ghuser, List<string> warnings)
    {
        var copied = new List<string>();
        if (ghuser.Count == 0)
            return copied;
        var uoDir = Path.Combine(UserObjectsDirectory(target), name);
        Directory.CreateDirectory(uoDir);
        var ours = _registry.Custom().SelectMany(x => x.Links).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var skipped = new List<string>();
        foreach (var f in ghuser)
        {
            var dest = Path.Combine(uoDir, Path.GetFileName(f));
            if ((File.Exists(dest) && !ours.Contains(dest)) || copied.Contains(dest, StringComparer.OrdinalIgnoreCase))
            {
                skipped.Add(Path.GetFileName(dest));
                continue;
            }

            File.Copy(f, dest, overwrite: true);
            if (_motw.Has(dest))
                _motw.Remove(dest);
            copied.Add(dest);
        }

        if (skipped.Count > 0)
            warnings.Add(L.T("CustomInstaller.66", $"В {uoDir} уже есть файлы, созданные не YakUI, — не перезаписаны: {string.Join(", ", skipped)}."));
        return copied;
    }

    /// <summary>FR-57g: файлы <c>.no&lt;N&gt;</c> рядом с <c>.gha</c> для версий Rhino, в которых плагин не загружается.</summary>
    private static List<string> SkipIn(CustomInstallRequest r, string directory)
    {
        if (r.SkipMajors.Count == 0 || !Directory.Exists(directory))
            return [];
        var gha = Directory.EnumerateFiles(directory, "*.gha", SearchOption.AllDirectories).ToList();
        return r.SkipMajors.Where(GhNoLoad.CanSwitch).SelectMany(m => GhNoLoad.Disable(gha, m)).ToList();
    }

    private string? _sharedSource;

    private HashSet<string> OurLinks() => _registry.All().SelectMany(x => x.Links).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Общая раскладка (FR-101a) во временной папке рядом с корнем: из .yak — распаковка, из архива — подготовленная папка.
    /// Исходная распакованная папка удаляется после копирования объектов и модулей.
    /// </summary>
    private (PluginLayoutPlan Plan, string Temp) PrepareShared(CustomInstallRequest r)
    {
        Directory.CreateDirectory(r.Root);
        string source;
        if (r.YakFile is not null)
        {
            source = Path.Combine(r.Root, ".yakui-tmp-" + Guid.NewGuid().ToString("N"));
            BuiltInInstaller.Extract(r.YakFile, source, new ExtractLimits());
        }
        else
        {
            source = r.PreparedDirectory ?? throw new ArgumentException(L.T("CustomInstaller.68", $"Нет ни файла .yak, ни папки."), nameof(r));
        }

        _sharedSource = source;
        var plan = PluginLayout.Plan(source, LayoutKind.Shared);
        if (plan.IsEmpty)
            throw new InstallFailedException(L.T("FileImport.72", $"В архиве нет .gha, .ghpy, .rhp или .ghuser."));
        var temp = Path.Combine(r.Root, ".yakui-tmp-" + Guid.NewGuid().ToString("N"));
        PluginLayout.CopyTo(plan, temp);
        return (plan, temp);
    }

    /// <summary>Снять Mark-of-the-Web со всех файлов папки и записать в журнал «метка снята с N файлов» (FR-103).</summary>
    private void Unblock(string folder, string action)
    {
        var count = ThirdPartyPlugin.Unblock(folder, _motw);
        if (count > 0)
            _journal?.Write("unblock", action, "ok", details: new { folder, files = count, message = L.T("CustomInstaller.Unblocked", $"Метка Mark-of-the-Web снята с {count} файлов.") });
    }

    /// <summary>
    /// «Grasshopper Libraries» (FR-101a): всё содержимое папки плагина (или подпапки среды цели) как есть — в
    /// <c>Libraries\&lt;Имя&gt;\</c>, имя — по <c>.gha</c>; <c>.ghuser</c> — в <c>UserObjects\&lt;Имя&gt;\</c>. Папка с тем же
    /// именем, созданная не YakUI, не трогается. Запись в реестре — папка и объекты (удаление по реестру, FR-102).
    /// </summary>
    private CustomInstallResult InstallToLibraries(CustomInstallRequest r)
    {
        string? source = r.PreparedDirectory;
        try
        {
            var destination = Path.Combine(r.Root, r.PackageName);
            var ours = _registry.Custom().Any(x => x.Mode == InstallMode.GhLibraries && string.Equals(x.Path, destination, StringComparison.OrdinalIgnoreCase));
            if (Directory.Exists(destination) && !ours)
                throw new InstallFailedException(L.T("GhLibraries.Foreign", $"Папка {destination} уже есть и создана не YakUI — не перезаписывается."));
            if (RunningRhino(r.Target) is { } held)
                throw new InstallFailedException(L.T("GhLibraries.Running", $"Запущен Rhino ({held}): он может держать сборки в {destination}. Закройте Rhino и повторите."));

            // .yak в режиме Libraries (FR-101a): распаковка и та же раскладка; .ghlink не создаётся.
            if (r.YakFile is not null)
            {
                Directory.CreateDirectory(r.Root);
                source = Path.Combine(r.Root, ".yakui-tmp-" + Guid.NewGuid().ToString("N"));
                BuiltInInstaller.Extract(r.YakFile, source, new ExtractLimits());
            }

            if (source is null)
                throw new ArgumentException(L.T("CustomInstaller.68", $"Нет ни файла .yak, ни папки."), nameof(r));
            var plan = PluginLayout.Plan(source, LayoutKind.Shared);
            if (plan.IsEmpty)
                throw new InstallFailedException(L.T("FileImport.72", $"В архиве нет .gha, .ghpy, .rhp или .ghuser."));
            if (plan.Files.Count > 0)
            {
                GhLibrariesInstall.Place(plan, r.Root, destination);
                Unblock(destination, $"{r.PackageName} {r.Version}"); // FR-103
            }

            var warnings = new List<string>(plan.Warnings);
            var oldRecords = _registry.Custom().Where(x => x.Mode == InstallMode.GhLibraries && string.Equals(x.Path, destination, StringComparison.OrdinalIgnoreCase)).ToList();
            // Объекты прежней установки в Libraries — свои, перезаписываются; лишние удаляются после копирования.
            var userObjects = CopyUserObjects(r.Target, r.PackageName, plan.UserObjects, warnings);
            var scripts = CopyScripts(r, plan.PythonModules, warnings);
            var noLoad = SkipIn(r, destination);
            var links = userObjects.Concat(scripts).Concat(noLoad).ToList();
            foreach (var old in oldRecords)
            {
                foreach (var link in old.Links.Where(l => !links.Contains(l, StringComparer.OrdinalIgnoreCase)))
                    TryDeleteFile(link);
                _registry.Remove(old.Id);
            }
            _registry.Add(new InstallRecord(0, StandardInstaller.TargetKey(r.Target), r.PackageName, r.Version, destination, InstallMethod.BuiltIn, r.Sha256, _time.GetUtcNow())
            {
                Mode = InstallMode.GhLibraries,
                Root = r.Root,
                Links = links,
                Source = r.Source,
                SourceFile = r.SourceFile,
            });
            var copied = Directory.Exists(destination) ? Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories).Count() : 0;
            _journal?.Write("install", $"{r.PackageName} {r.Version} → {destination}", "gh-libraries", details: new { files = copied, userObjects, scripts, r.Source, r.SourceFile, warnings });
            return new CustomInstallResult(r.PackageName, r.Version, destination, InstallMode.GhLibraries, null, [], userObjects, warnings);
        }
        finally
        {
            if (source is not null)
                BuiltInInstaller.DeleteQuietly(source);
        }
    }

    /// <param name="targetKey">Ключ версии Rhino, за которой записана установка; null — <paramref name="target"/>.
    /// Libraries и своя папка действуют во всех версиях Rhino и удаляются при любой выбранной (FR-55a).</param>
    public CustomUninstallResult Uninstall(RhinoTarget target, string name, string? root = null, string? targetKey = null)
    {
        using var rir = RirLock.Enter(); // FR-57b
        var key = targetKey ?? StandardInstaller.TargetKey(target);
        var records = _registry.Custom()
            .Where(r => r.TargetKey == key && r.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && (root is null || string.Equals(r.Root, root, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (records.Count == 0)
            throw new InstallFailedException(L.T("CustomInstaller.61", $"YakUI не ставил {name} по пользовательскому пути для {target.DisplayName}."));

        // Папки и ссылки, которые числятся и за другой версией Rhino (общая папка версии, общая .ghlink), не трогаются:
        // снимается только запись этой цели.
        var others = _registry.Custom().Where(o => !records.Any(r => r.Id == o.Id)).ToList();
        bool SharedDir(string path) => others.Any(o => string.Equals(o.Path, path, StringComparison.OrdinalIgnoreCase));
        bool SharedLink(string link) => others.Any(o => o.Links.Contains(link, StringComparer.OrdinalIgnoreCase));

        // Запущенный Rhino может держать загруженные сборки — тогда удаление прошло бы частично (FR-48): отказ, ничего не удалено.
        // «Только распаковать» Rhino не загружает — проверка не нужна.
        if (records.Any(r => r.Mode is InstallMode.Custom or InstallMode.GhLibraries) && RunningRhino(target) is { } held)
            throw new InstallFailedException(L.T("CustomInstaller.60", $"Не удалось удалить {name}: запущен Rhino ({held}) и может держать файлы пакета. Закройте Rhino и повторите. Ничего не удалено."));

        // FR-57b: X.ghlink.off, отключённая открытым Revit, — отказ, ничего не удалено; иначе удаляется вместе с плагином.
        foreach (var off in records.SelectMany(r => r.Links).Where(l => !SharedLink(l) && l.EndsWith(GhLinks.Extension, StringComparison.OrdinalIgnoreCase))
                     .Select(l => l + RirJournal.OffSuffix).Where(File.Exists))
        {
            if (OffHeldBy?.Invoke(off) is { } holder)
                throw new InstallFailedException(L.T("CustomInstaller.70", $"Не удалось удалить {name}: ссылку отключил открытый {holder}. Закройте Revit и повторите. Ничего не удалено."));
        }

        // Сначала папки (атомарно; занятые файлы — ошибка, ничего не удалено), потом ссылки.
        var running = false;
        var moved = new List<(string From, string Temp)>();
        try
        {
            foreach (var r in records.Where(r => Directory.Exists(r.Path) && !SharedDir(r.Path)))
            {
                var temp = Path.Combine(r.Root ?? Path.GetDirectoryName(Path.GetDirectoryName(r.Path)!)!, StandardUninstaller.DeletePrefix + Guid.NewGuid().ToString("N"));
                DirectoryMove.Run(r.Path, temp);
                moved.Add((r.Path, temp));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            foreach (var (from, temp) in moved)
                Directory.Move(temp, from);
            throw new InstallFailedException(L.T("CustomInstaller.59", $"Не удалось удалить {name}: файлы заняты ({e.Message}). {(running ? L.T("CustomInstaller.58", $"Закройте Rhino и повторите. ") : "")}Ничего не удалено."), e);
        }

        foreach (var (_, temp) in moved)
            BuiltInInstaller.DeleteQuietly(temp);

        var removedLinks = new List<string>();
        foreach (var r in records)
        {
            var packageDir = Path.GetDirectoryName(r.Path)!;
            foreach (var link in r.Links.Where(l => !SharedLink(l)))
            {
                var removed = link.EndsWith(GhLinks.Extension, StringComparison.OrdinalIgnoreCase)
                    ? GhLinks.Remove(link, packageDir)
                    : TryDeleteFile(link);
                if (removed)
                    removedLinks.Add(link);
                // Копия, отключённая RIR_PluginManager (FR-57b), — тоже наша ссылка: удаляется, если ведёт в папку пакета.
                var off = link + RirJournal.OffSuffix;
                if (link.EndsWith(GhLinks.Extension, StringComparison.OrdinalIgnoreCase) && File.Exists(off) && GhLinks.Remove(off, packageDir))
                    removedLinks.Add(off);
            }

            // Пустая папка UserObjects\<Имя> и manifest.txt с пустой папкой пакета.
            foreach (var uoDir in r.Links.Where(l => !SharedLink(l) && !l.EndsWith(GhLinks.Extension, StringComparison.OrdinalIgnoreCase)).Select(Path.GetDirectoryName).OfType<string>().Distinct()
                         .Where(d => !Path.GetFileName(d).Equals("scripts", StringComparison.OrdinalIgnoreCase))) // scripts Rhino — не наша папка
                TryDeleteEmpty(uoDir);
            // Libraries — общая папка Grasshopper: её саму не трогаем, только свою подпапку (FR-101a).
            if (r.Mode != InstallMode.GhLibraries && Directory.Exists(packageDir) && !Directory.EnumerateDirectories(packageDir).Any())
            {
                TryDeleteFile(Path.Combine(packageDir, "manifest.txt"));
                TryDeleteEmpty(packageDir);
            }

            _registry.Remove(r.Id);
        }

        _journal?.Write("uninstall", $"{name} → {records[0].Root} (Rhino {target.Major})", "custom",
            details: new { versions = records.Select(r => r.Version), removedLinks });
        return new CustomUninstallResult(name, records.Select(r => r.Version).ToList(), removedLinks);
    }

    /// <summary>
    /// FR-47: пакет стоит и в стандартном профиле цели, и по пользовательскому пути — возможна двойная загрузка.
    /// </summary>
    public IReadOnlyList<string> Duplicates(RhinoTarget target, IEnumerable<string> standardPackages)
    {
        var custom = _registry.Custom().Where(r => r.TargetKey == StandardInstaller.TargetKey(target) && r.Mode == InstallMode.Custom)
            .Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return standardPackages.Where(custom.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Готовая папка (импорт) → <c>&lt;Root&gt;/&lt;Name&gt;/&lt;Version&gt;</c> атомарно, с manifest.txt.</summary>
    private static BuiltInResult PlaceDirectory(string source, string root, string name, string version)
    {
        var packageDir = Path.Combine(root, name);
        var versionDir = Path.Combine(packageDir, version);
        Directory.CreateDirectory(packageDir);
        var replaced = Directory.Exists(versionDir);
        string? backup = null;
        if (replaced)
        {
            backup = Path.Combine(root, ".yakui-tmp-old-" + Guid.NewGuid().ToString("N"));
            DirectoryMove.Run(versionDir, backup);
        }

        try
        {
            DirectoryMove.Run(source, versionDir);
        }
        catch
        {
            if (backup is not null)
                Directory.Move(backup, versionDir);
            throw;
        }

        if (backup is not null)
            BuiltInInstaller.DeleteQuietly(backup);
        File.WriteAllText(Path.Combine(packageDir, "manifest.txt"), version + "\n");
        return new BuiltInResult(name, version, versionDir, replaced);
    }

    private static bool TryRemoveDirectory(string dir, string root)
    {
        if (!Directory.Exists(dir))
            return true;
        var temp = Path.Combine(root, StandardUninstaller.DeletePrefix + Guid.NewGuid().ToString("N"));
        try
        {
            DirectoryMove.Run(dir, temp);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        BuiltInInstaller.DeleteQuietly(temp);
        return true;
    }

    private static bool TryDeleteFile(string path)
    {
        try
        {
            if (!File.Exists(path))
                return false;
            File.Delete(path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void TryDeleteEmpty(string dir)
    {
        try
        {
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
