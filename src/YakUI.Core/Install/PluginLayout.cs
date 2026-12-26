using YakUI.Core.Compat;
using YakUI.Core.Localization;
using YakUI.Core.Targets;

namespace YakUI.Core.Install;

/// <summary>Куда раскладывается плагин (FR-101a): общая папка (Libraries, своя папка через <c>.ghlink</c>) или папка версии пакета.</summary>
public enum LayoutKind
{
    /// <summary>Libraries и своя папка: общие для Rhino 7, 8 и Rhino.Inside — только одна подпапка среды (net48).</summary>
    Shared,

    /// <summary>Папка версии пакета в <c>packages\&lt;N.0&gt;</c>: все подпапки сред, Rhino выбирает сам.</summary>
    Package,
}

/// <summary>Файл папки плагина: откуда и куда (путь относительно папки плагина).</summary>
public sealed record LayoutFile(string Source, string Relative);

/// <summary>Раскладка архива (FR-101a, FR-57d): что куда кладётся и что сказать пользователю.</summary>
public sealed record PluginLayoutPlan(
    IReadOnlyList<LayoutFile> Files,
    IReadOnlyList<string> UserObjects,
    IReadOnlyList<string> PythonModules,
    string? RuntimeFolder,
    IReadOnlyList<string> Warnings)
{
    /// <summary>Есть что ставить: файлы плагина, объекты или модули.</summary>
    public bool IsEmpty => Files.Count == 0 && UserObjects.Count == 0 && PythonModules.Count == 0;
}

/// <summary>
/// «Ничего из архива не теряется» (FR-101a, решение владельца 2026-12-13): сами раскладываются только <c>.ghuser</c>
/// (в общих режимах — в <c>UserObjects\&lt;Имя&gt;\</c>, в пакете остаются в папке пакета) и <c>.py</c> (в <c>scripts</c>,
/// FR-57d); всё остальное — как есть, со структурой, в папку плагина. Папка с <c>.gha</c> становится корнем папки плагина,
/// остальное содержимое архива — относительно корня архива. В общих папках из подпапок сред — только <c>net48</c>
/// (иначе загрузится дважды или сломается в Rhino 7); если в архиве только net7.0/net8.0 — она, с предупреждением.
/// Содержимое выбранной подпапки среды кладётся прямо в папку плагина. Совпадение путей — не перезаписывается, предупреждение. <c>manifest.yml</c> корня (метаданные .yak) не копируется.
/// </summary>
public static class PluginLayout
{
    public static PluginLayoutPlan Plan(string prepared, LayoutKind kind)
    {
        var pluginFolder = ThirdPartyPlugin.PluginFolder(prepared) ?? prepared;
        var runtimeDirs = Directory.EnumerateDirectories(pluginFolder)
            .Select(d => (Dir: d, Fw: GhLinks.ParseFramework(Path.GetFileName(d))))
            .Where(x => x.Fw is not null && Directory.EnumerateFiles(x.Dir, "*", SearchOption.AllDirectories).Any(ThirdPartyPlugin.IsPluginFile))
            .Select(x => (x.Dir, Fw: x.Fw!.Value))
            .ToList();

        var warnings = new List<string>();
        string? keep = null;
        if (kind == LayoutKind.Shared && runtimeDirs.Count > 0)
        {
            var fx = runtimeDirs.Where(x => x.Fw.Kind == DotNetRuntimeKind.NetFramework).OrderByDescending(x => x.Fw.Version).Select(x => x.Dir).FirstOrDefault();
            if (fx is not null)
            {
                keep = fx;
            }
            else
            {
                keep = runtimeDirs.OrderByDescending(x => x.Fw.Version).First().Dir;
                warnings.Add(L.T("PluginLayout.OnlyCore",
                    $"В архиве только сборка для {Path.GetFileName(keep)}: плагин будет работать только в Rhino 8 на .NET 7/8 (не в Rhino 7 и не в Rhino 8 на .NET Framework)."));
            }
        }

        var files = new List<LayoutFile>();
        var userObjects = new List<string>();
        var python = new List<string>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skipped = new List<string>();
        foreach (var file in Directory.EnumerateFiles(prepared, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
        {
            var fromRoot = Path.GetRelativePath(prepared, file);
            if (fromRoot.Equals("manifest.yml", StringComparison.OrdinalIgnoreCase))
                continue;
            if (keep is not null && runtimeDirs.Any(r => !string.Equals(r.Dir, keep, StringComparison.OrdinalIgnoreCase) && IsUnder(file, r.Dir)))
                continue; // другая подпапка среды — не в общую папку (исходный архив остаётся, FR-102)

            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext == ".ghuser" && kind == LayoutKind.Shared)
            {
                userObjects.Add(file);
                continue;
            }

            if (ext == ".py" && !InExamples(fromRoot))
            {
                python.Add(file);
                if (kind == LayoutKind.Shared)
                    continue; // FR-57d: в общих режимах — только в scripts; в пакете оригинал остаётся и в папке пакета
            }

            // Выбранная подпапка среды в общей папке — её содержимое прямо в папку плагина (одна сборка, без вложенности).
            var relative = keep is not null && IsUnder(file, keep) ? Path.GetRelativePath(keep, file)
                : IsUnder(file, pluginFolder) ? Path.GetRelativePath(pluginFolder, file) : fromRoot;
            if (!taken.Add(relative))
            {
                skipped.Add(relative);
                continue;
            }

            files.Add(new LayoutFile(file, relative));
        }

        if (skipped.Count > 0)
            warnings.Add(L.T("PluginLayout.Same", $"В архиве совпадают пути — не перезаписаны: {string.Join(", ", skipped)}."));
        var runtimeFolder = keep is null ? null : Path.GetFileName(keep);
        return new PluginLayoutPlan(files, userObjects, python, runtimeFolder, warnings);
    }

    /// <summary>Скопировать файлы плана в <paramref name="destination"/> (создаётся).</summary>
    public static void CopyTo(PluginLayoutPlan plan, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var f in plan.Files)
        {
            var dest = Path.Combine(destination, f.Relative);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(f.Source, dest, overwrite: false);
        }
    }

    /// <summary>Файл в папке примеров (Examples, Samples, Demo…) — <c>.py</c> оттуда не модуль, а пример.</summary>
    public static bool InExamples(string relative) =>
        relative.Replace('\\', '/').Split('/').SkipLast(1).Any(s =>
            s.Contains("example", StringComparison.OrdinalIgnoreCase) || s.Contains("sample", StringComparison.OrdinalIgnoreCase)
            || s.Contains("demo", StringComparison.OrdinalIgnoreCase) || s.Contains("tutorial", StringComparison.OrdinalIgnoreCase));

    /// <summary>Картинка для <c>icon</c> в <c>manifest.yml</c> (FR-101b): файл с «icon» в имени, иначе первая картинка корня.</summary>
    public static string? Icon(PluginLayoutPlan plan)
    {
        static bool Image(string f) => Path.GetExtension(f).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg";
        var images = plan.Files.Where(f => Image(f.Relative)).ToList();
        return (images.FirstOrDefault(f => Path.GetFileName(f.Relative).Contains("icon", StringComparison.OrdinalIgnoreCase))
                ?? images.FirstOrDefault(f => !f.Relative.Contains(Path.DirectorySeparatorChar)))?.Relative.Replace('\\', '/');
    }

    private static bool IsUnder(string path, string folder) =>
        path.StartsWith(folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Python-модули плагинов (FR-57d): IronPython Rhino ищет модули в <c>%APPDATA%\McNeel\Rhinoceros\&lt;N.0&gt;\scripts</c>
/// без подпапок — копии <c>.py</c> кладутся прямо туда; чужой файл с тем же именем не перезаписывается.
/// </summary>
public static class PythonModules
{
    /// <summary>
    /// 0.4.15 (FR-57d): копии модулей удалённого плагина, оставшиеся в scripts версий Rhino (поставлены до 0.4.9 или не через
    /// YakUI), — по имени файла; файлы, записанные в реестре за другими установками, не трогаются.
    /// </summary>
    public static IReadOnlyList<string> Leftovers(IEnumerable<RhinoTarget> targets, IEnumerable<string> modules, ISet<string> ownedByOthers) =>
        targets.Select(ScriptsDirectory).Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany(dir => modules.Select(Path.GetFileName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Select(n => Path.Combine(dir, n)))
            .Where(f => File.Exists(f) && !ownedByOthers.Contains(f))
            .ToList();

    /// <summary>Папка <c>scripts</c> версии Rhino цели.</summary>
    public static string ScriptsDirectory(RhinoTarget t)
    {
        var rhinoceros = Path.GetDirectoryName(Path.GetDirectoryName(t.UserPackagesDirectory.TrimEnd('\\', '/'))!)!;
        return Path.Combine(rhinoceros, t.ProfileKey, "scripts");
    }

    /// <summary>Модули, которые заняли бы чужие файлы (есть в <c>scripts</c>, но не в <paramref name="ours"/>).</summary>
    public static IReadOnlyList<string> Conflicts(RhinoTarget t, IEnumerable<string> modules, ISet<string> ours)
    {
        var dir = ScriptsDirectory(t);
        return modules.Select(m => Path.Combine(dir, Path.GetFileName(m)))
            .Where(d => File.Exists(d) && !ours.Contains(d) && !SameContent(d, modules.First(m => Path.GetFileName(m).Equals(Path.GetFileName(d), StringComparison.OrdinalIgnoreCase))))
            .Select(Path.GetFileName).OfType<string>().ToList();
    }

    /// <summary>
    /// Копии модулей в <c>scripts</c> цели. Чужой файл — только при <paramref name="overwriteForeign"/>, иначе пропуск и
    /// предупреждение. Возвращает пути копий (для реестра установок).
    /// </summary>
    public static List<string> Copy(RhinoTarget t, IReadOnlyList<string> modules, ISet<string> ours, bool overwriteForeign, List<string> warnings, YakUI.Core.Platform.IMarkOfTheWeb? motw = null)
    {
        var copied = new List<string>();
        if (modules.Count == 0)
            return copied;
        var dir = ScriptsDirectory(t);
        Directory.CreateDirectory(dir);
        var skipped = new List<string>();
        foreach (var m in modules)
        {
            var dest = Path.Combine(dir, Path.GetFileName(m));
            if (copied.Contains(dest, StringComparer.OrdinalIgnoreCase))
                continue;
            if (File.Exists(dest) && !ours.Contains(dest) && !overwriteForeign && !SameContent(dest, m))
            {
                skipped.Add(Path.GetFileName(dest));
                continue;
            }

            File.Copy(m, dest, overwrite: true);
            if (motw is not null && motw.Has(dest))
                motw.Remove(dest);
            copied.Add(dest);
        }

        if (skipped.Count > 0)
            warnings.Add(L.T("PythonModules.Foreign", $"В {dir} уже есть файлы, не относящиеся к этому плагину, — не перезаписаны: {string.Join(", ", skipped)}."));
        return copied;
    }

    private static bool SameContent(string a, string b)
    {
        try
        {
            return new FileInfo(a).Length == new FileInfo(b).Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
        }
        catch (IOException)
        {
            return false;
        }
    }
}
