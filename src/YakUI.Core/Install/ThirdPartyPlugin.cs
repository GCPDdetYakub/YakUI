using System.Globalization;
using System.Reflection.PortableExecutable;
using System.Text;
using YakUI.Core.Archive;
using YakUI.Core.Cli;
using YakUI.Core.Localization;
using YakUI.Core.Logging;
using YakUI.Core.Targets;
using YakUI.Core.Tools;
using YakUI.Core.Versioning;

namespace YakUI.Core.Install;

/// <summary>Откуда взята версия стороннего плагина (FR-101b).</summary>
public enum PluginVersionSource
{
    /// <summary>
    /// Версия плагина для Grasshopper: из <c>GH_AssemblyInfo</c> по IL без выполнения кода (до «Установить») или то, что
    /// прочитал <c>yak spec</c>.
    /// </summary>
    Grasshopper,

    /// <summary>Дата сборки самого позднего <c>.gha</c>/<c>.rhp</c> из заголовка файла.</summary>
    BuildDate,

    /// <summary>Дата сборки неверна (вне 2007…сегодня) — дата файла внутри архива.</summary>
    FileDate,

    /// <summary>Отдельный файл без верной даты сборки — сегодняшняя дата, черновик.</summary>
    Draft,

    /// <summary>Версия файла или сборки <c>.gha</c>/<c>.rhp</c>, если не шаблонная (1.0.0.0, 0.0.0.0).</summary>
    FileVersion,

    /// <summary>0.4.13: версия из имени папки или архива (<c>meerkat_v1.6.1</c>, <c>ladybug 0.0.69</c>).</summary>
    FolderName,
}

/// <summary>Паспорт пакета, собираемого из стороннего плагина (FR-101b): поля можно поправить в окне установки.</summary>
public sealed record PluginPassport(
    string Name,
    string Version,
    PluginVersionSource VersionSource,
    string? Description,
    IReadOnlyList<string> Authors,
    string? Url)
{
    /// <summary>Версия файла (<c>AssemblyFileVersion</c>) — только подсказка.</summary>
    public string? FileVersionHint { get; init; }
}

/// <summary>Где уже стоит плагин с тем же файлом <c>.gha</c> (ОВ-20, FR-101b).</summary>
public sealed record GhaLocation(string Package, string? Version, InstallMode Mode, string Path, string GhaFile);

/// <summary>
/// Сторонний плагин без <c>.yak</c> (zip / папка / <c>.gha</c>, FR-101a, FR-101b): папка плагина в подготовленной папке,
/// имя по <c>.gha</c>, версия (версия для Grasshopper → дата сборки из заголовка файла → дата файла → черновик),
/// <c>manifest.yml</c> для <c>yak build</c>, поиск того же <c>.gha</c> среди установленного (ОВ-20).
/// </summary>
public static partial class ThirdPartyPlugin
{
    /// <summary>Нижняя граница верной даты сборки: старше — ошибка заголовка (детерминированная сборка и т. п.).</summary>
    public static readonly DateTime MinBuildDate = new(2007, 1, 1);

    public static bool IsPluginFile(string f) => Path.GetExtension(f).ToLowerInvariant() is ".gha" or ".rhp" or ".ghpy";

    public static bool IsGha(string f) => Path.GetExtension(f).Equals(".gha", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Папка плагина: общая папка всех <c>.gha</c>/<c>.rhp</c>/<c>.ghpy</c>; подпапки сред (net48, net7.0…) поднимаются к
    /// родителю. null — плагинов нет.
    /// </summary>
    public static string? PluginFolder(string prepared)
    {
        var dirs = Directory.EnumerateFiles(prepared, "*", SearchOption.AllDirectories)
            .Where(IsPluginFile)
            .Select(f => Path.GetDirectoryName(Path.GetFullPath(f))!)
            .Select(d => GhLinks.ParseFramework(Path.GetFileName(d)) is not null ? Path.GetDirectoryName(d)! : d)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (dirs.Count == 0)
            return null;
        var common = dirs[0];
        foreach (var d in dirs.Skip(1))
        {
            while (!IsUnder(d, common))
                common = Path.GetDirectoryName(common)!;
        }

        return common;
    }

    private static bool IsUnder(string path, string folder) =>
        string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Файлы <c>.gha</c> плагина (имена — для поиска того же плагина, ОВ-20).</summary>
    public static IReadOnlyList<string> GhaFiles(string folder) =>
        Directory.EnumerateFiles(folder, "*.gha", SearchOption.AllDirectories).ToList();

    /// <summary>Имя по файлу <c>.gha</c> (Elk → <c>Elk2</c>, FR-101a): самый крупный <c>.gha</c>, иначе <c>.rhp</c>.</summary>
    public static string NameFromFiles(string folder, string fallback)
    {
        var main = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(IsPluginFile)
            .OrderBy(f => IsGha(f) ? 0 : 1)
            .ThenByDescending(f => new FileInfo(f).Length)
            .FirstOrDefault();
        return SafeName(main is null ? fallback : Path.GetFileNameWithoutExtension(main));
    }

    /// <summary>Дата сборки из заголовка PE (TimeDateStamp, UTC); null — не PE или заголовок не читается.</summary>
    public static DateTime? BuildDate(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            using var pe = new PEReader(stream);
            var stamp = pe.PEHeaders.CoffHeader.TimeDateStamp;
            return DateTimeOffset.FromUnixTimeSeconds((uint)stamp).UtcDateTime;
        }
        catch (Exception e) when (e is BadImageFormatException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>«ГГГГ.М.Д» (FR-101b): 2016.2.1.</summary>
    public static string FormatDate(DateTime d) => string.Create(CultureInfo.InvariantCulture, $"{d.Year}.{d.Month}.{d.Day}");

    /// <summary>
    /// Версия по файлам (FR-101b): дата сборки самого позднего <c>.gha</c>/<c>.rhp</c>; дата вне 2007…сегодня — неверная,
    /// тогда дата файла (в архиве или папке); для отдельного файла без верной даты сборки — сегодняшняя дата, черновик.
    /// </summary>
    public static (string Version, PluginVersionSource Source) VersionFromFiles(string folder, bool looseFile, DateTime today)
    {
        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".gha" or ".rhp").ToList();
        var built = files.Select(BuildDate).OfType<DateTime>().Where(d => d >= MinBuildDate && d.Date <= today.Date).ToList();
        if (built.Count > 0)
            return (FormatDate(built.Max()), PluginVersionSource.BuildDate);
        if (looseFile || files.Count == 0)
            return (FormatDate(today), PluginVersionSource.Draft);
        return (FormatDate(files.Max(File.GetLastWriteTime)), PluginVersionSource.FileDate);
    }

    /// <summary>
    /// Версия без выполнения кода плагина (FR-101b, до «Установить»): (а) <c>GH_AssemblyInfo.Version</c>, если геттер
    /// возвращает строку-литерал; (б) версия файла или сборки, если не шаблонная; (в) дата сборки (<see cref="VersionFromFiles"/>).
    /// </summary>
    public static (string Version, PluginVersionSource Source) VersionWithoutRunning(string folder, bool looseFile, DateTime today, Func<string, Version?>? fileVersion = null, IEnumerable<string>? names = null)
    {
        var gha = GhaFiles(folder);
        foreach (var file in gha)
        {
            if (GhAssemblyInfoReader.ReadVersion(file) is { } v && IsUsableVersion(v) && !IsTemplateVersion(v))
                return (v.Trim(), PluginVersionSource.Grasshopper);
        }

        var plugins = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(IsPluginFile).Where(f => !f.EndsWith(".ghpy", StringComparison.OrdinalIgnoreCase));
        foreach (var file in plugins)
        {
            var found = (fileVersion?.Invoke(file) is { } fv && !IsTemplateVersion(fv.ToString()) ? fv : null)
                        ?? (GhAssemblyInfoReader.ReadAssemblyVersion(file) is { } av && !IsTemplateVersion(av.ToString()) ? av : null);
            if (found is not null)
                return (found.Revision <= 0 ? found.ToString(3) : found.ToString(), PluginVersionSource.FileVersion); // 1.2.7.0 → 1.2.7
        }

        // 0.4.13: имя архива и папок внутри (от папки плагина до сборки) — перед датой сборки.
        var candidates = (names ?? []).Concat(gha.Select(g => Path.GetRelativePath(folder, Path.GetDirectoryName(g) ?? folder))
                .SelectMany(rel => rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)))
            .Append(Path.GetFileName(folder.TrimEnd('\\', '/')));
        if (VersionFromNames(candidates) is { } named)
            return (named, PluginVersionSource.FolderName);

        return VersionFromFiles(folder, looseFile, today);
    }

    // Версия в имени: после начала, пробела, «_» или «-», возможно с «v»; не меньше двух чисел через точку.
    [System.Text.RegularExpressions.GeneratedRegex(@"(?:^|[\s_\-])[vV]?(?<v>\d+(?:\.\d+){1,3})(?=$|[\s_\-()\[\]])")]
    private static partial System.Text.RegularExpressions.Regex NameVersion();

    /// <summary>
    /// 0.4.13: версия из имени папки или архива — <c>meerkat_v1.6.1</c>, <c>Tool-2.0.3</c>, <c>ladybug 0.0.69</c>, расширение
    /// архива отбрасывается; первое имя с версией (не шаблонной).
    /// </summary>
    public static string? VersionFromName(string name)
    {
        var bare = System.Text.RegularExpressions.Regex.Replace(name.Trim(), @"\.(zip|7z|rar|yak|gha|rhp)$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var m = NameVersion().Matches(bare).LastOrDefault();
        return m is not null && !IsTemplateVersion(m.Groups["v"].Value) && IsUsableVersion(m.Groups["v"].Value) ? m.Groups["v"].Value : null;
    }

    public static string? VersionFromNames(IEnumerable<string> names) =>
        names.Where(n => !string.IsNullOrWhiteSpace(n) && n != ".").Select(VersionFromName).FirstOrDefault(v => v is not null);

    /// <summary>Шаблонная версия проекта: 1.0.0.0, 0.0.0.0 (и их короткие формы).</summary>
    public static bool IsTemplateVersion(string v)
    {
        // Из одних нулей (0, 0.0, 0.0.0.0…) или 1.0.0.0 с любым числом компонентов (1, 1.0, 1.0.0) — значения шаблона проекта.
        var parts = v.Trim().Split('.');
        if (parts.Length is 0 or > 4 || parts.Any(p => p.Length == 0 || !p.All(char.IsDigit)))
            return false;
        var numbers = parts.Select(p => long.Parse(p, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        return numbers.Skip(1).All(n => n == 0) && numbers[0] is 0 or 1;
    }

    /// <summary>Версия файла не шаблонная (FR-101b): <see cref="IsTemplateVersion(string)"/> для <see cref="System.Version"/>.</summary>
    public static bool IsTemplateVersion(Version v) => IsTemplateVersion(v.ToString());

    /// <summary>Версия, пригодная для пакета: не шаблон <c>&lt;version&gt;</c> и разбирается как версия пакета.</summary>
    public static bool IsUsableVersion(string? v) =>
        !string.IsNullOrWhiteSpace(v) && !v.Contains('<', StringComparison.Ordinal) && PackageVersion.TryParse(v, out _);

    /// <summary>Поле <c>url</c>: e-mail убирается (FR-101b); несколько адресов — остаются только ссылки http(s) (FR-30).</summary>
    public static string? CleanUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Contains('<', StringComparison.Ordinal))
            return null;
        url = url.Trim();
        if (url.Contains(' ', StringComparison.Ordinal))
        {
            var links = YakUI.Core.Catalog.UrlParts.Split(url).Where(p => p.IsLink).Select(p => p.Text).ToList();
            return links.Count == 0 ? null : string.Join(' ', links);
        }

        if (url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            return null;
        if (url.Contains('@', StringComparison.Ordinal) && !url.Contains("://", StringComparison.Ordinal))
            return null;
        return url;
    }

    /// <summary>Имя пакета: буквы, цифры, «-», «_», «.» (как у Yak); пробелы — «-».</summary>
    public static string SafeName(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s.Trim())
            sb.Append(char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : c == ' ' ? '-' : '\0');
        var name = sb.ToString().Replace("\0", "", StringComparison.Ordinal).Trim('.', '-');
        return name.Length == 0 ? "Plugin" : name;
    }

    /// <summary>
    /// Паспорт: имя, описание и авторы — из <c>yak spec</c> (если он выполнялся), иначе имя по <c>.gha</c>; версия — из
    /// <c>yak spec</c>, если это не шаблон, иначе по файлам (<see cref="VersionFromFiles"/>).
    /// </summary>
    public static PluginPassport Passport(YakManifest? spec, string pluginFolder, bool looseFile, DateTime today, Func<string, Version?>? fileVersion = null, IEnumerable<string>? names = null)
    {
        var name = spec?.Name is { } n && !n.Contains('<', StringComparison.Ordinal) ? SafeName(n) : NameFromFiles(pluginFolder, "Plugin");
        var (version, source) = IsUsableVersion(spec?.Version)
            ? (spec!.Version!.Trim(), PluginVersionSource.Grasshopper)
            : VersionWithoutRunning(pluginFolder, looseFile, today, fileVersion, names);
        string? hint = null;
        if (fileVersion is not null)
        {
            hint = Directory.EnumerateFiles(pluginFolder, "*.gha", SearchOption.AllDirectories)
                .Select(fileVersion).OfType<Version>().Where(v => !IsTemplateVersion(v)).Max()?.ToString();
        }

        var description = spec?.Description is { } d && !d.Contains("<description>", StringComparison.Ordinal) ? d.Trim() : null;
        var authors = (spec?.Authors ?? []).Where(a => !a.Contains('<', StringComparison.Ordinal)).ToList();
        return new PluginPassport(name, version, source, description, authors, CleanUrl(spec?.Url)) { FileVersionHint = hint };
    }

    /// <summary>
    /// Новая версия того же пакета (FR-101b): пустые поля паспорта — автор, описание, url — заполняются из
    /// <c>manifest.yml</c> уже установленной версии; найденные у этой версии поля не затираются.
    /// </summary>
    public static PluginPassport FillFrom(PluginPassport p, YakManifest? existing)
    {
        if (existing is null)
            return p;
        static bool Real(string s) => !string.IsNullOrWhiteSpace(s) && !s.Contains('<', StringComparison.Ordinal) && s != "Unknown" && s != "Неизвестный автор";
        var authors = p.Authors.Count > 0 ? p.Authors : existing.Authors.Where(Real).ToList();
        var description = p.Description ?? (existing.Description is { } d && Real(d) && !d.Equals(existing.Name, StringComparison.OrdinalIgnoreCase) ? d.Trim() : null);
        return p with { Authors = authors, Description = description, Url = p.Url ?? CleanUrl(existing.Url) };
    }

    /// <summary><c>manifest.yml</c> папки версии; null — нет или не читается.</summary>
    public static YakManifest? ReadManifest(string versionDirectory)
    {
        try
        {
            var path = Path.Combine(versionDirectory, "manifest.yml");
            return File.Exists(path) ? YakManifest.Parse(File.ReadAllText(path).TrimStart('\uFEFF')) : null;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// <c>manifest.yml</c> пакета из паспорта (FR-101b; строки — в одинарных кавычках YAML): name, version, authors,
    /// description, url (первая ссылка http(s), без e-mail), icon — если в архиве есть картинка.
    /// </summary>
    public static string ManifestYaml(PluginPassport p, string? icon = null)
    {
        static string Q(string s) => "'" + s.Replace("'", "''", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal) + "'";
        var sb = new StringBuilder();
        sb.Append("---\n");
        sb.Append("name: ").Append(Q(p.Name)).Append('\n');
        sb.Append("version: ").Append(Q(p.Version)).Append('\n');
        sb.Append("authors:\n");
        // Package Manager ждёт автора; без сведений — нейтральное «Unknown» (не русская заглушка: её видно в _PackageManager).
        foreach (var a in p.Authors.DefaultIfEmpty("Unknown"))
            sb.Append("- ").Append(Q(a)).Append('\n');
        sb.Append("description: ").Append(Q(string.IsNullOrWhiteSpace(p.Description) ? p.Name : p.Description!)).Append('\n');
        if (YakUI.Core.Catalog.UrlParts.FirstLink(p.Url) is { } url)
            sb.Append("url: ").Append(Q(url)).Append('\n');
        if (icon is not null)
            sb.Append("icon: ").Append(Q(icon)).Append('\n');
        return sb.ToString();
    }

    /// <summary>
    /// Где в цели уже стоит плагин с тем же файлом <c>.gha</c> (ОВ-20): по имени файла без учёта регистра, достаточно
    /// одного совпадения. Смотрятся профиль пакетов цели (активные версии), установки YakUI в свою папку для этой цели и
    /// установки в <c>Libraries</c> (папка общая для всех версий Rhino).
    /// </summary>
    public static IReadOnlyList<GhaLocation> FindSameGha(IEnumerable<string> ghaFileNames, RhinoTarget target, ProfileScanner scanner, InstallRegistry registry)
    {
        var names = ghaFileNames.Select(Path.GetFileName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new List<GhaLocation>();
        if (names.Count == 0)
            return found;

        void Look(string dir, string package, string? version, InstallMode mode)
        {
            if (!Directory.Exists(dir))
                return;
            foreach (var f in Directory.EnumerateFiles(dir, "*.gha", SearchOption.AllDirectories))
            {
                if (names.Contains(Path.GetFileName(f)))
                {
                    found.Add(new GhaLocation(package, version, mode, dir, Path.GetFileName(f)));
                    return;
                }
            }
        }

        foreach (var p in scanner.Scan(target.UserPackagesDirectory))
        {
            if (p.ActiveVersion is { } v)
                Look(Path.Combine(p.Directory, v), p.Name, v, InstallMode.Standard);
        }

        var key = StandardInstaller.TargetKey(target);
        foreach (var r in registry.Custom().Where(r => r.TargetKey == key || r.Mode == InstallMode.GhLibraries))
        {
            if (!found.Any(x => string.Equals(x.Path, r.Path, StringComparison.OrdinalIgnoreCase)))
                Look(r.Path, r.Name, r.Version, r.Mode);
        }

        return found;
    }

    /// <summary>Снять Mark-of-the-Web со всех файлов папки (FR-103); число снятых меток.</summary>
    public static int Unblock(string folder, YakUI.Core.Platform.IMarkOfTheWeb motw)
    {
        var count = 0;
        if (!Directory.Exists(folder))
            return 0;
        foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            if (motw.Has(f))
            {
                motw.Remove(f);
                count++;
            }
        }

        return count;
    }

    /// <summary>0.4.22 (FR-101d): источник (файл, архив или папка) помечен Windows как скачанный из интернета.</summary>
    public static bool IsMarked(string source, YakUI.Core.Platform.IMarkOfTheWeb motw)
    {
        try
        {
            return Directory.Exists(source) ? Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Any(motw.Has) : motw.Has(source);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Паспорт импортируемого источника без выполнения кода (FR-101b): по сборкам; сборок нет (только <c>.ghuser</c> и
    /// <c>.py</c>, houGh — FR-101e) — имя и версия по имени архива, папки или файла.
    /// </summary>
    public static PluginPassport PassportOf(ImportPlan plan, string prepared, DateTime today, Func<string, Version?>? fileVersion)
    {
        string[] names = plan.TopFolder is { } top ? [top, Path.GetFileName(plan.File)] : [Path.GetFileName(plan.File)]; // 0.4.16: сначала папка в архиве
        if (PluginFolder(prepared) is { } folder)
            return Passport(null, folder, looseFile: plan.Kind is ImportKind.GhAssembly or ImportKind.RhinoPlugin, today, fileVersion, names);
        return new PluginPassport(SafeName(plan.Name), plan.Version,
            VersionFromNames(names) is not null ? PluginVersionSource.FolderName : PluginVersionSource.Draft, null, [], null);
    }

    internal static void CopyTree(string from, string to, Func<string, bool>? include = null)
    {
        // Папки создаются только под копируемые файлы: исключённые .ghuser не оставляют пустых подпапок.
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            if (include is not null && !include(file))
                continue;
            var dest = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);
        }
    }
}
