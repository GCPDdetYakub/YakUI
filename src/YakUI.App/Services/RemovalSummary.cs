using System.Globalization;
using YakUI.App.Resources;

namespace YakUI.App.Services;

/// <summary>
/// 0.4.16 (п. 6): что удаляется — группами: «Папка: %APPDATA%\Grasshopper\Libraries\hough013», «Объекты: 14 файлов в
/// UserObjects\hough013», «Python-модули: 7.0\scripts\houGH.py, 8.0\scripts\houGH.py»; полный список — отдельно.
/// </summary>
public static class RemovalSummary
{
    private const int MaxFiles = 5000;

    public static (IReadOnlyList<string> Groups, IReadOnlyList<string> Files) Of(IEnumerable<string> folders, IEnumerable<string> links)
    {
        var groups = new List<string>();
        var files = new List<string>();
        var objectDirs = new List<(string Dir, int Count)>();

        void AddObjects(string dir, int count)
        {
            var i = objectDirs.FindIndex(o => string.Equals(o.Dir, dir, StringComparison.OrdinalIgnoreCase));
            if (i >= 0)
                objectDirs[i] = (dir, objectDirs[i].Count + count);
            else
                objectDirs.Add((dir, count));
        }

        var all = folders.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // .no<N> внутри папки плагина удаляются вместе с ней — отдельной строкой не показываются.
        links = links.Where(l => !all.Any(f => l.StartsWith(f.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)));
        foreach (var folder in all)
        {
            var inside = List(folder);
            files.AddRange(inside);
            if (IsUserObjects(folder))
                AddObjects(folder, inside.Count(f => f.EndsWith(".ghuser", StringComparison.OrdinalIgnoreCase)));
            else
                groups.Add(Strings.Rm_Folder + ": " + Short(folder));
        }

        var py = new List<string>();
        var other = new List<string>();
        foreach (var link in links.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            files.Add(link);
            if (link.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
                py.Add(Scripts(link));
            else if (link.EndsWith(".ghuser", StringComparison.OrdinalIgnoreCase))
                AddObjects(Path.GetDirectoryName(link) ?? link, 1);
            else
                other.Add(Short(link));
        }

        // FR-57c (0.4.19): сборки → модули Python → объекты, внутри — по алфавиту.
        groups.Sort(StringComparer.CurrentCultureIgnoreCase);
        if (py.Count > 0)
            groups.Add(Strings.Rm_Python + ": " + string.Join(", ", py.Order(StringComparer.OrdinalIgnoreCase)));
        foreach (var (dir, count) in objectDirs.OrderBy(o => o.Dir, StringComparer.CurrentCultureIgnoreCase))
            groups.Add(Strings.Rm_Objects + ": " + string.Format(CultureInfo.CurrentCulture, Strings.Rm_ObjectsIn, count, Grasshopper(dir)));
        if (other.Count > 0)
            groups.Add(Strings.Rm_Files + ": " + string.Join(", ", other));
        return (groups, files.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    private static List<string> List(string path)
    {
        try
        {
            return File.Exists(path) ? [path]
                : Directory.Exists(path) ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Take(MaxFiles).ToList()
                : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool IsUserObjects(string path) =>
        path.Contains("\\Grasshopper\\UserObjects\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>«…\Grasshopper\UserObjects\hough013» → «UserObjects\hough013».</summary>
    private static string Grasshopper(string path)
    {
        var i = path.IndexOf("\\Grasshopper\\", StringComparison.OrdinalIgnoreCase);
        return i >= 0 ? path[(i + "\\Grasshopper\\".Length)..] : Short(path);
    }

    /// <summary>«…\McNeel\Rhinoceros\7.0\scripts\houGH.py» → «7.0\scripts\houGH.py».</summary>
    private static string Scripts(string path)
    {
        var i = path.IndexOf("\\Rhinoceros\\", StringComparison.OrdinalIgnoreCase);
        return i >= 0 ? path[(i + "\\Rhinoceros\\".Length)..] : Short(path);
    }

    /// <summary>Путь с %APPDATA% / %LOCALAPPDATA% вместо начала.</summary>
    public static string Short(string path)
    {
        foreach (var (name, folder) in new[]
                 {
                     ("%APPDATA%", Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)),
                     ("%LOCALAPPDATA%", Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
                 })
        {
            if (folder.Length > 0 && path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                return name + path[folder.TrimEnd('\\').Length..];
        }

        return path;
    }
}
