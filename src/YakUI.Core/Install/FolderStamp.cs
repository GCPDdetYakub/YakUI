namespace YakUI.Core.Install;

/// <summary>
/// 0.4.13: быстрая проверка «изменилось ли что-то на диске» без сканирования — даты изменения папок
/// (packages\&lt;N.0&gt;, Libraries, UserObjects, scripts) и их подпапок первого уровня (папки плагинов и версий).
/// 0.4.18: и число записей в них — часы Windows идут шагами, и две записи подряд нередко оставляют у папки одну и ту же дату.
/// </summary>
public static class FolderStamp
{
    public static string Of(IEnumerable<string> roots)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var root in roots)
        {
            sb.Append(root).Append('|');
            try
            {
                if (!Directory.Exists(root))
                {
                    sb.Append("-;");
                    continue;
                }

                sb.Append(Directory.GetLastWriteTimeUtc(root).Ticks).Append('/').Append(Count(root)).Append(';');
                foreach (var d in Directory.EnumerateDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                    sb.Append(Path.GetFileName(d)).Append(':').Append(Directory.GetLastWriteTimeUtc(d).Ticks).Append('/').Append(Count(d)).Append(';');
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                sb.Append("!;");
            }
        }

        return sb.ToString();
    }

    private static int Count(string folder)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(folder).Count();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return -1;
        }
    }
}
