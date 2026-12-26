namespace YakUI.Core.Cli;

/// <summary>
/// Короткая причина ошибки yak для сообщения в одну строку (п. 12в 0.4.8): первая содержательная строка вывода.
/// Полный вывод уже записан в журнал при вызове (FR-16).
/// </summary>
public static class YakOutput
{
    private const int MaxLength = 200;

    public static string FirstLine(string? output)
    {
        var line = (output ?? "").Replace("\r", "", StringComparison.Ordinal).Split('\n')
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.Length > 0 && !l.StartsWith("Package directory:", StringComparison.OrdinalIgnoreCase)
                                 && !l.StartsWith("Downloading", StringComparison.OrdinalIgnoreCase)
                                 && !l.StartsWith("Searching", StringComparison.OrdinalIgnoreCase)
                                 && !l.StartsWith("at ", StringComparison.Ordinal)) ?? "";
        return line.Length > MaxLength ? line[..MaxLength] + "…" : line;
    }
}
