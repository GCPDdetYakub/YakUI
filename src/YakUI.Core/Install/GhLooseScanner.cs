namespace YakUI.Core.Install;

/// <summary>Где найден плагин, поставленный не через YakUI (FR-57).</summary>
public enum LooseKind
{
    /// <summary>Файл или папка в <c>%APPDATA%\Grasshopper\Libraries</c>.</summary>
    Libraries,

    /// <summary>Папка по ссылке <c>.ghlink</c> из <c>Libraries</c> (её подпапки Grasshopper не смотрит, 21.6).</summary>
    Link,

    /// <summary><c>%APPDATA%\Grasshopper\UserObjects</c>: подпапка или файл <c>.ghuser</c> в корне.</summary>
    UserObjects,

    /// <summary>
    /// Папка из настроек Grasshopper (<c>grasshopper_kernel.xml</c>, «Assemblies:Folders»), без подпапок. Убирается в настройках
    /// Grasshopper, не удалением файлов: YakUI этот файл не изменяет.
    /// </summary>
    SettingsFolder,
}

/// <summary>
/// Плагин Grasshopper вне реестра YakUI (FR-57). <see cref="Location"/> — что удаляется: папка в Libraries / UserObjects,
/// отдельный файл в их корне или сама ссылка <c>.ghlink</c> (папка по ссылке не трогается).
/// </summary>
public sealed record LoosePlugin(string Name, string Version, PluginVersionSource VersionFrom, LooseKind Kind, string Location, IReadOnlyList<string> Files)
{
    /// <summary>Папка по ссылке (для <see cref="LooseKind.Link"/>).</summary>
    public string? LinkTarget { get; init; }

    /// <summary>Имена <c>.gha</c> без пути — для пометки «загружается дважды».</summary>
    public IEnumerable<string> GhaNames => Files.Where(ThirdPartyPlugin.IsGha).Select(Path.GetFileName).OfType<string>();

    /// <summary>
    /// FR-57a: <c>.ghuser</c> рядом со сборками в <c>Libraries</c> или в папке по <c>.ghlink</c> — Grasshopper их не загружает
    /// (только из <c>UserObjects</c>, 21.11). Пусто — всё на месте.
    /// </summary>
    public IReadOnlyList<string> MisplacedUserObjects { get; init; } = [];

    /// <summary>FR-57c: привязанные объекты (.ghuser из UserObjects) — часть плагина, удаляются вместе с ним.</summary>
    public IReadOnlyList<string> BoundObjects { get; init; } = [];

    /// <summary>FR-57c: папки или файлы привязанных объектов — в Корзину вместе с плагином.</summary>
    public IReadOnlyList<string> BoundLocations { get; init; } = [];

    /// <summary>FR-57c: как привязаны объекты — «folder» или «tab:&lt;вкладка&gt;»; null — не привязаны.</summary>
    public string? BoundBy { get; init; }

    /// <summary>FR-57c: полное имя (папка или файл как на диске) — для карточки и поиска.</summary>
    public string? FullName { get; init; }

    /// <summary>0.4.17 (FR-57c): имя по папке / сборке — для поиска пакета с таким именем в каталоге (имя колоды, п. 1).</summary>
    public string? CleanName { get; init; }

    /// <summary>0.4.16 (FR-57c): привязанные группы объектов — части колоды («Объекты · N» по каждой).</summary>
    public IReadOnlyList<LoosePlugin> Groups { get; init; } = [];

    /// <summary>
    /// 0.4.16: установка YakUI (Libraries / своя папка) — только кандидат для привязки объектов, своей строки не даёт.
    /// </summary>
    public bool IsHost { get; init; }

    /// <summary>0.4.16: ключ установки YakUI для ручной привязки (имя папки); null — по месту на диске.</summary>
    public string? HostKey { get; init; }

    /// <summary>0.4.13: имя из метаданных сборки, если оно не стало именем строки, — для карточки и поиска.</summary>
    public string? AssemblyTitle { get; init; }

    /// <summary>Папка, от которой считаются подпапки при переносе в <c>UserObjects\&lt;Имя&gt;\</c>.</summary>
    public string SourceRoot => LinkTarget ?? (Directory.Exists(Location) ? Location : Path.GetDirectoryName(Location) ?? Location);
}

/// <summary>
/// FR-57: сканирование <c>Libraries</c> (<c>.gha</c>, <c>.ghpy</c>, в подпапках), ссылок <c>.ghlink</c> в нём и
/// <c>UserObjects</c> (<c>.ghuser</c>). Одна строка на папку верхнего уровня, файлы в корне — по строке на файл.
/// Записанное в реестре YakUI пропускается. Имя — по папке или файлу, версия — по правилам FR-101b.
/// </summary>
public static class GhLooseScanner
{
    /// <summary>
    /// Глубина обхода подпапок <c>Libraries</c> (0 — только корень). Подбирается по проверке на Rhino 7/8: какие уровни
    /// Grasshopper загружает сам.
    /// </summary>
    public const int LibrariesDepth = 8;

    private static readonly string[] LibraryExtensions = [".gha", ".ghpy"];

    public static IReadOnlyList<LoosePlugin> Scan(string librariesDirectory, string userObjectsDirectory, IReadOnlyCollection<string> knownPaths,
        DateTime today, Func<string, Version?>? fileVersion = null, IReadOnlyList<string>? settingsFolders = null, RirJournal? rir = null)
    {
        bool Known(string path) => knownPaths.Any(k => SameOrInside(path, k) || SameOrInside(k, path));

        // FR-57b: X.gha.off, X.ghpy.off, X.ghuser.off, X.ghlink.off из журнала RIR — часть плагина; чужие .off не видны.
        string? Bare(string f) => !f.EndsWith(RirJournal.OffSuffix, StringComparison.OrdinalIgnoreCase) ? f
            : rir?.For(f) is not null ? f[..^RirJournal.OffSuffix.Length] : null;
        bool IsLibraryFile(string f) => Bare(f) is { } b && GhLooseScanner.IsLibraryFile(b);
        bool IsUserObject(string f) => Bare(f) is { } b && GhLooseScanner.IsUserObject(b);
        bool IsLink(string f) => Bare(f) is { } b && b.EndsWith(GhLinks.Extension, StringComparison.OrdinalIgnoreCase);
        string NameOf(string f) => Path.GetFileNameWithoutExtension(Bare(f) ?? f);
        var result = new List<LoosePlugin>();

        if (Directory.Exists(librariesDirectory))
        {
            foreach (var file in SafeFiles(librariesDirectory).Where(f => IsLibraryFile(f) && !Known(f)))
                result.Add(Make(NameOf(file), LooseKind.Libraries, file, [file], looseFile: true));

            foreach (var dir in SafeDirectories(librariesDirectory).Where(d => !Known(d)))
            {
                var all = FilesTo(dir, LibrariesDepth - 1).ToList();
                var files = all.Where(IsLibraryFile).ToList();
                if (files.Count > 0)
                    result.Add(Make(Path.GetFileName(dir), LooseKind.Libraries, dir, files, looseFile: false) with
                    {
                        MisplacedUserObjects = all.Where(IsUserObject).ToList(), // FR-57a
                    });
            }

            foreach (var link in SafeFiles(librariesDirectory).Where(f => IsLink(f) && !Known(f)))
            {
                if (GhLinks.ReadTarget(link) is not { } target || !Directory.Exists(target))
                    continue;
                var files = SafeFiles(target).Where(IsLibraryFile).ToList(); // только сама папка, без подпапок (21.6)
                if (files.Count > 0)
                    result.Add(Make(NameOf(link), LooseKind.Link, link, files, looseFile: false) with
                    {
                        LinkTarget = target,
                        MisplacedUserObjects = FilesTo(target, LibrariesDepth - 1).Where(IsUserObject).ToList(), // FR-57a: и во вложенных
                    });
            }
        }

        // Папки из настроек Grasshopper — наравне с папками по .ghlink: только сама папка, без подпапок.
        foreach (var folder in (settingsFolders ?? []).Where(f => Directory.Exists(f) && !Known(f)))
        {
            var files = SafeFiles(folder).Where(IsLibraryFile).ToList();
            if (files.Count > 0)
                result.Add(Make(Path.GetFileName(folder.TrimEnd('\\')), LooseKind.SettingsFolder, folder, files, looseFile: false));
        }

        if (Directory.Exists(userObjectsDirectory))
        {
            foreach (var file in SafeFiles(userObjectsDirectory).Where(f => IsUserObject(f) && !Known(f)))
                result.Add(Make(NameOf(file), LooseKind.UserObjects, file, [file], looseFile: true));
            foreach (var dir in SafeDirectories(userObjectsDirectory).Where(d => !Known(d)))
            {
                var files = FilesTo(dir, int.MaxValue).Where(IsUserObject).ToList();
                if (files.Count > 0)
                    result.Add(Make(Path.GetFileName(dir), LooseKind.UserObjects, dir, files, looseFile: false));
            }
        }

        return result;

        LoosePlugin Make(string name, LooseKind kind, string location, IReadOnlyList<string> files, bool looseFile)
        {
            var (version, source) = Version(files, looseFile, today, fileVersion, Path.GetFileName(location));
            return new LoosePlugin(ThirdPartyPlugin.SafeName(name), version, source, kind, location, files);
        }
    }

    /// <summary>
    /// Версия по FR-101b: версия файла <c>.gha</c> (кроме 0.0 и шаблонной 1.0.0.0), иначе дата сборки, иначе дата файла.
    /// </summary>
    internal static (string Version, PluginVersionSource Source) Version(IReadOnlyList<string> files, bool looseFile, DateTime today, Func<string, Version?>? fileVersion, string? locationName = null)
    {
        var gha = files.Where(f => ThirdPartyPlugin.IsGha(f.EndsWith(RirJournal.OffSuffix, StringComparison.OrdinalIgnoreCase) ? f[..^RirJournal.OffSuffix.Length] : f)).ToList();
        // 1.0.0.0 — значение шаблона проекта, версией плагина его не считаем.
        if (fileVersion is not null && gha.Select(fileVersion).OfType<Version>().Where(v => !ThirdPartyPlugin.IsTemplateVersion(v)).Max() is { } v)
            return (v.ToString(), PluginVersionSource.Grasshopper);
        // 0.4.13: версия из имени папки (или файла) — перед датой сборки.
        if (locationName is not null && ThirdPartyPlugin.VersionFromName(locationName) is { } named)
            return (named, PluginVersionSource.FolderName);
        var built = gha.Select(ThirdPartyPlugin.BuildDate).OfType<DateTime>().Where(d => d >= ThirdPartyPlugin.MinBuildDate && d.Date <= today.Date).ToList();
        if (built.Count > 0)
            return (ThirdPartyPlugin.FormatDate(built.Max()), PluginVersionSource.BuildDate);
        var dates = files.Select(f => File.GetLastWriteTime(f)).Where(d => d.Year > 1980).ToList();
        return dates.Count > 0 ? (ThirdPartyPlugin.FormatDate(dates.Max()), PluginVersionSource.FileDate) : (ThirdPartyPlugin.FormatDate(today), PluginVersionSource.Draft);
    }

    internal static bool IsLibraryFile(string f) => LibraryExtensions.Contains(Path.GetExtension(f).ToLowerInvariant());

    internal static bool IsUserObject(string f) => Path.GetExtension(f).Equals(".ghuser", StringComparison.OrdinalIgnoreCase);

    /// <summary>Файлы папки и подпапок до глубины <paramref name="depth"/> (0 — только сама папка).</summary>
    private static IEnumerable<string> FilesTo(string dir, int depth)
    {
        foreach (var f in SafeFiles(dir))
            yield return f;
        if (depth <= 0)
            yield break;
        foreach (var sub in SafeDirectories(dir))
        {
            foreach (var f in FilesTo(sub, depth - 1))
                yield return f;
        }
    }

    private static IEnumerable<string> SafeFiles(string dir)
    {
        try
        {
            return Directory.GetFiles(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static IEnumerable<string> SafeDirectories(string dir)
    {
        try
        {
            return Directory.GetDirectories(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool SameOrInside(string path, string root)
    {
        var p = Path.GetFullPath(path).TrimEnd('\\');
        var r = Path.GetFullPath(root).TrimEnd('\\');
        return p.Equals(r, StringComparison.OrdinalIgnoreCase) || p.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase);
    }
}
