using System.Text;
using System.Text.RegularExpressions;
using YakUI.Core.Targets;

namespace YakUI.Core.Install;

/// <summary>
/// FR-57d: модули Python плагинов. Импорты берутся только из кода компонентов GhPython: объект <c>.ghuser</c> — архив GH_IO
/// (deflate), в нём поле <c>Object</c> — вложенный сжатый архив, в котором строковые поля <c>CodeInput</c> и есть код
/// (без GH_IO.dll и без выполнения). В коде пропускаются комментарии, строки и docstring; импорт — только строка
/// <c>import X[, Y]</c> или <c>from X import …</c>. Описания и подсказки объекта не читаются. При сомнении метки нет.
/// </summary>
public static partial class PythonImports
{
    [GeneratedRegex(@"^[ \t]*(?:from[ \t]+(?<m>[A-Za-z_]\w*)(?:\.[A-Za-z_]\w*)*[ \t]+import\b|import[ \t]+(?<list>[A-Za-z_][\w.]*(?:[ \t]+as[ \t]+[A-Za-z_]\w*)?(?:[ \t]*,[ \t]*[A-Za-z_][\w.]*(?:[ \t]+as[ \t]+[A-Za-z_]\w*)?)*)[ \t]*(?:;|$))", RegexOptions.Multiline)]
    private static partial Regex ImportLine();

    /// <summary>Встроенные модули IronPython и среды Rhino/Grasshopper — не ищутся в папках.</summary>
    private static readonly HashSet<string> Builtin = new(StringComparer.OrdinalIgnoreCase)
    {
        "__future__", "__builtin__", "builtins", "clr", "clrtype", "scriptcontext", "rhinoscriptsyntax", "rhinoscript", "ghpythonlib", "ghpython",
        "rhinoinside", "rhino", "system", "grasshopper", "eto", "microsoft", "gh_io", "rhinocommon", "rhinopython", "ghdoc", "ghenv",
        "sys", "os", "math", "cmath", "re", "time", "datetime", "itertools", "operator", "struct", "thread", "socket", "select",
        "array", "binascii", "zlib", "marshal", "gc", "imp", "errno", "nt", "signal", "cpickle", "cstringio", "exceptions",
        "_collections", "_functools", "_random", "_struct", "_weakref", "_warnings", "_codecs", "_io", "_locale", "_md5", "_sha",
        "_sha256", "_sha512", "_socket", "_ssl", "_sre", "_csv", "_bisect", "_heapq", "_ctypes", "_winreg", "msvcrt", "mmap",
        "copy_reg", "future_builtins", "xxsubtype", "unicodedata", "zipimport", "wpf", "pyexpat", "_ast", "_bytesio", "_fileio",
    };


    /// <summary>Имена модулей верхнего уровня, которые импортирует код GhPython объекта (без выполнения); кэш по файлу.</summary>
    public static IReadOnlySet<string> Of(string ghuser) =>
        FileParseCache.GetSet(ghuser, "ghuser.imports", ParseFile, StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> ParseFile(string ghuser)
    {
        var data = GhIdentity.ReadGhUserHead(ghuser, 16 * 1024 * 1024, out var n);
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (data is not null)
        {
            foreach (var code in CodeOf(data.AsSpan(0, n).ToArray()))
                result.UnionWith(Parse(code));
        }

        return result;
    }

    /// <summary>
    /// Код компонентов GhPython из распакованного архива объекта: поле <c>Object</c> (массив байтов, тип 0x14) — вложенный
    /// deflate-архив; в нём строковые поля <c>CodeInput</c> (тип 0x0A, строка .NET с 7-битной длиной).
    /// </summary>
    public static IReadOnlyList<string> CodeOf(byte[] outer)
    {
        var result = new List<string>();
        Walk(outer, 0, result);
        return result;
    }

    /// <summary>Вложенные архивы (объект, документ кластера…) — до 4 уровней; в каждом — поля <c>CodeInput</c>.</summary>
    private static void Walk(byte[] archive, int depth, List<string> result)
    {
        result.AddRange(StringItems(archive, "CodeInput"));
        if (depth >= 4)
            return;
        foreach (var blob in ByteBlobs(archive))
        {
            try
            {
                using var z = new System.IO.Compression.DeflateStream(new MemoryStream(blob), System.IO.Compression.CompressionMode.Decompress);
                using var ms = new MemoryStream();
                z.CopyTo(ms);
                Walk(ms.ToArray(), depth + 1, result);
            }
            catch (InvalidDataException)
            {
                // не сжатый архив (картинка и т. п.) — пропустить
            }
        }
    }

    /// <summary>Все поля-массивы байтов: <c>FF FF FF FF 14 00 00 00 &lt;длина&gt; &lt;байты&gt;</c>.</summary>
    private static IEnumerable<byte[]> ByteBlobs(byte[] data)
    {
        ReadOnlySpan<byte> key = [0xFF, 0xFF, 0xFF, 0xFF, 0x14, 0, 0, 0];
        var list = new List<byte[]>();
        var i = 0;
        while (i < data.Length)
        {
            var at = data.AsSpan(i).IndexOf(key);
            if (at < 0)
                break;
            var p = i + at + key.Length;
            if (p + 4 <= data.Length && BitConverter.ToInt32(data, p) is var len and > 0 && p + 4 + len <= data.Length)
            {
                list.Add(data.AsSpan(p + 4, len).ToArray());
                i = p + 4 + len;
            }
            else
            {
                i = p;
            }
        }

        return list;
    }

    private static byte[] Name(string name) => [(byte)name.Length, .. Encoding.ASCII.GetBytes(name)];

    private static IEnumerable<string> StringItems(byte[] data, string name)
    {
        var key = Name(name);
        for (var i = data.AsSpan().IndexOf(key); i >= 0;)
        {
            var p = i + key.Length + 4;
            if (p + 4 <= data.Length && BitConverter.ToInt32(data, p) == 0x0A)
            {
                p += 4;
                int len = 0, shift = 0;
                while (p < data.Length && shift < 35)
                {
                    var b = data[p++];
                    len |= (b & 0x7F) << shift;
                    shift += 7;
                    if ((b & 0x80) == 0)
                        break;
                }

                if (len > 0 && p + len <= data.Length)
                    yield return Encoding.UTF8.GetString(data, p, len);
            }

            var next = data.AsSpan(i + 1).IndexOf(key);
            i = next < 0 ? -1 : i + 1 + next;
        }
    }

    /// <summary>Код без комментариев, строк и docstring (переводы строк сохраняются — номера строк те же).</summary>
    public static string StripCode(string code)
    {
        var sb = new StringBuilder(code.Length);
        var i = 0;
        while (i < code.Length)
        {
            var c = code[i];
            if (c == '#')
            {
                while (i < code.Length && code[i] != '\n')
                    i++;
                continue;
            }

            if (c is '"' or '\'')
            {
                var triple = i + 2 < code.Length && code[i + 1] == c && code[i + 2] == c;
                var q = triple ? new string(c, 3) : c.ToString();
                i += q.Length;
                while (i < code.Length)
                {
                    if (code[i] == '\\')
                    {
                        i += 2;
                        continue;
                    }

                    if (string.CompareOrdinal(code, i, q, 0, q.Length) == 0)
                    {
                        i += q.Length;
                        break;
                    }

                    if (!triple && code[i] == '\n')
                        break;
                    if (code[i] == '\n')
                        sb.Append('\n');
                    i++;
                }

                sb.Append("\"\"");
                continue;
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    /// <summary>Модули из текста кода (верхний уровень имени: <c>import a.b</c> → <c>a</c>).</summary>
    public static IReadOnlySet<string> Parse(string code)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in ImportLine().Matches(StripCode(code).Replace("\r", "", StringComparison.Ordinal)))
        {
            if (m.Groups["m"].Success)
            {
                result.Add(m.Groups["m"].Value);
                continue;
            }

            foreach (var part in m.Groups["list"].Value.Split(','))
            {
                var name = part.Trim().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)[0];
                result.Add(name.Split('.')[0]);
            }
        }

        return result;
    }

    /// <summary>
    /// Ищется ли модуль вообще: не встроенный и не пространство имён .NET (с заглавной буквы — Rhino, System, Grasshopper…).
    /// </summary>
    public static bool IsSearched(string module) => !Builtin.Contains(module) && module.Length > 0 && !char.IsUpper(module[0]);

    /// <summary>
    /// Папки поиска модулей IronPython цели (FR-57d, проверено владельцем): <c>&lt;Rhino&gt;\Plug-ins\IronPython\Lib</c>,
    /// <c>%APPDATA%\McNeel\Rhinoceros\&lt;N.0&gt;\Plug-ins\IronPython (814d908a-…)\settings\lib</c> и <c>scripts</c>.
    /// </summary>
    public static IReadOnlyList<string> SearchDirectories(RhinoTarget t)
    {
        var scripts = PythonModules.ScriptsDirectory(t);
        var profile = Path.GetDirectoryName(scripts)!;
        var settings = Path.Combine(profile, "Plug-ins", "IronPython (814d908a-e25c-493d-97e9-ee3861957f49)", "settings");
        return
        [
            scripts,
            Path.Combine(t.InstallPath, "Plug-ins", "IronPython", "Lib"),
            Path.Combine(settings, "lib"),
            .. SettingsSearchPaths(settings),
        ];
    }

    /// <summary>
    /// Пути, которые добавляют другие программы (ladybug_tools и т. п.): <c>SearchPaths</c> из <c>settings-Scheme__*.xml</c>
    /// настроек IronPython — только чтение; разделитель «;».
    /// </summary>
    public static IReadOnlyList<string> SettingsSearchPaths(string settingsDirectory)
    {
        var result = new List<string>();
        try
        {
            if (!Directory.Exists(settingsDirectory))
                return result;
            foreach (var file in Directory.EnumerateFiles(settingsDirectory, "settings-Scheme__*.xml"))
            {
                var doc = System.Xml.Linq.XDocument.Load(file);
                foreach (var e in doc.Descendants("entry").Where(e => (string?)e.Attribute("key") == "SearchPaths"))
                    result.AddRange(e.Value.Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(Environment.ExpandEnvironmentVariables));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            // не прочитали — путей нет; лишняя метка не ставится: см. Mark (при сомнении — без метки)
        }

        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Модуль есть в папке поиска: <c>имя.py</c> / <c>имя.pyc</c> или пакет <c>имя\__init__.py</c>.</summary>
    public static bool Exists(string module, IEnumerable<string> directories) =>
        directories.Any(d => File.Exists(Path.Combine(d, module + ".py")) || File.Exists(Path.Combine(d, module + ".pyc"))
                             || File.Exists(Path.Combine(d, module + ".pyd")) || File.Exists(Path.Combine(d, module + ".dll"))
                             || Directory.Exists(Path.Combine(d, module)));

    /// <summary>
    /// Пометить строки «Установленных»: модули плагина в <c>scripts</c> (из реестра установки и по импорту объектов) и
    /// недостающие модули. Личные скрипты пользователя, не связанные с плагином, не показываются.
    /// </summary>
    public static IReadOnlyList<InstalledItem> Mark(IReadOnlyList<InstalledItem> items, RhinoTarget target, IReadOnlyList<string>? searchDirectories = null)
    {
        var dirs = searchDirectories ?? SearchDirectories(target);
        var scripts = dirs[0];
        return items.Select(i =>
        {
            var links = (i.CustomRecord?.Links ?? []).Concat(i.ThirdPartyRecord?.Links ?? []).ToList();
            var registered = links.Where(l => l.EndsWith(".py", StringComparison.OrdinalIgnoreCase) && File.Exists(l));
            var imports = ObjectsOf(i, links).SelectMany(Of).Where(IsSearched).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var byImport = imports.Select(m => Path.Combine(scripts, m + ".py")).Where(File.Exists);
            var modules = registered.Concat(byImport).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
            // При сомнении метки нет: нет стандартной библиотеки Rhino для сверки или у плагина свои скомпилированные модули (.ghpy).
            var canJudge = Directory.Exists(dirs[1]) && !HasOwnCompiledModules(i);
            var missing = canJudge ? imports.Where(m => !Exists(m, dirs)).Order(StringComparer.OrdinalIgnoreCase).ToList() : [];
            return modules.Count == 0 && missing.Count == 0 ? i : i with { PythonModules = modules, MissingPythonModules = missing };
        }).ToList();
    }

    private static bool HasOwnCompiledModules(InstalledItem i)
    {
        try
        {
            var dirs = new[] { i.Loose?.SourceRoot, i.VersionDirectory, i.CustomRecord?.Path }.OfType<string>().Where(Directory.Exists);
            return dirs.Any(d => Directory.EnumerateFiles(d, "*.ghpy", SearchOption.AllDirectories).Any());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true; // не смогли проверить — сомнение
        }
    }

    private static IEnumerable<string> ObjectsOf(InstalledItem i, IEnumerable<string> links)
    {
        static bool IsGhUser(string f) => f.EndsWith(".ghuser", StringComparison.OrdinalIgnoreCase);
        var files = links.Where(IsGhUser).ToList();
        if (i.Loose is { } loose)
            files.AddRange(loose.Files.Where(IsGhUser).Concat(loose.BoundObjects.Where(IsGhUser)));
        if (i.Loose is null && i.VersionDirectory is { } dir && Directory.Exists(dir) && i.Scope != InstalledScope.Unpacked)
        {
            try
            {
                files.AddRange(Directory.EnumerateFiles(dir, "*.ghuser", SearchOption.AllDirectories));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // нет доступа — без объектов
            }
        }

        return files.Distinct(StringComparer.OrdinalIgnoreCase);
    }
}
