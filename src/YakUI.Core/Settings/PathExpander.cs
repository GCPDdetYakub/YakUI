using YakUI.Core.Localization;

namespace YakUI.Core.Settings;

/// <summary>
/// FR-41a: пути в полях настроек — как введены; при использовании раскрываются переменные окружения (<c>%USERPROFILE%</c>…),
/// относительный путь (<c>..\plugs</c>) считается от папки с <c>YakUI.exe</c>.
/// </summary>
public static class PathExpander
{
    /// <summary>Папка с YakUI.exe (в тестах подменяется).</summary>
    public static string BaseDirectory { get; set; } = AppContext.BaseDirectory;

    /// <summary>Раскрытый полный путь; пустая строка остаётся пустой.</summary>
    public static string Expand(string path)
    {
        var p = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (p.Length == 0)
            return p;
        return Path.GetFullPath(Path.IsPathFullyQualified(p) ? p : Path.Combine(BaseDirectory, p));
    }

    /// <summary>«→ D:\plugs» — когда введённое отличается от раскрытого; иначе null.</summary>
    public static string? Hint(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            var full = Expand(path);
            return string.Equals(full.TrimEnd('\\'), path.Trim().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ? null : "→ " + full;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>Папка по введённому пути: раскрытый путь или понятная ошибка (FR-41a: не тихий отказ).</summary>
    public static (string? Full, string? Error) ExistingDirectory(string path)
    {
        try
        {
            var full = Expand(path);
            if (full.Length == 0)
                return (null, L.T("PathExpander.Empty", $"Путь не указан."));
            return Directory.Exists(full) ? (full, null) : (null, L.T("PathExpander.NoDir", $"Папка не найдена: {full}"));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return (null, L.T("PathExpander.Bad", $"Неверный путь «{path}»: {e.Message}"));
        }
    }

    /// <summary>Файл по введённому пути — как <see cref="ExistingDirectory"/>.</summary>
    public static (string? Full, string? Error) ExistingFile(string path)
    {
        try
        {
            var full = Expand(path);
            if (full.Length == 0)
                return (null, L.T("PathExpander.Empty", $"Путь не указан."));
            return File.Exists(full) ? (full, null) : (null, L.T("PathExpander.NoFile", $"Файл не найден: {full}"));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return (null, L.T("PathExpander.Bad", $"Неверный путь «{path}»: {e.Message}"));
        }
    }
}
