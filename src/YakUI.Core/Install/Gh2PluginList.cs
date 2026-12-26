using System.Globalization;
using System.Text;

namespace YakUI.Core.Install;

/// <summary>Строка списка Grasshopper 2, которую добавил YakUI; <see cref="Written"/> — false: ждёт закрытия Rhino.</summary>
public sealed record Gh2Line(string Path, string TargetKey, string Package, bool Written);

/// <summary>
/// 0.4.19 (FR-57f): список плагинов Grasshopper 2, добавленных кнопкой «Install…» —
/// <c>%APPDATA%\Grasshopper2\Settings\CustomPluginInclude.txt</c>, полный путь к <c>.rhp</c> на строку. Чужие строки
/// сохраняются как есть, перед каждой записью — резервная копия, запись атомарная.
/// </summary>
public sealed class Gh2PluginList(string file, string backupDirectory, TimeProvider? time = null)
{
    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public string FilePath { get; } = file;

    /// <summary>Рядом с <c>%APPDATA%\Grasshopper\Libraries</c>.</summary>
    public static string DefaultPath(string grasshopperLibraries) =>
        Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(grasshopperLibraries.TrimEnd('\\')))!, "Grasshopper2", "Settings", "CustomPluginInclude.txt");

    /// <summary>Все пути списка, включая добавленные не YakUI.</summary>
    public IReadOnlyList<string> Paths() => Lines(Read().Text).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

    public bool Contains(string rhp) => Lines(Read().Text).Any(l => Same(l, rhp));

    /// <summary>Заменить строки (старый путь → новый; null — удалить) и дописать недостающие; false — менять нечего.</summary>
    public bool Edit(IReadOnlyDictionary<string, string?> replace, IEnumerable<string> add)
    {
        var (text, bom) = Read();
        var lines = new List<string>();
        foreach (var line in Lines(text))
        {
            var body = line.TrimEnd('\r', '\n');
            var match = replace.FirstOrDefault(r => Same(body, r.Key));
            if (match.Key is null)
                lines.Add(line);
            else if (match.Value is { } to && !lines.Any(l => Same(l, to)))
                lines.Add(to + line[body.Length..]);
        }

        var newLine = text.Contains('\n') && !text.Contains("\r\n", StringComparison.Ordinal) ? "\n" : "\r\n";
        foreach (var rhp in add)
        {
            if (lines.Any(l => Same(l, rhp)))
                continue;
            if (lines.Count > 0 && !lines[^1].EndsWith('\n'))
                lines[^1] += newLine;
            lines.Add(rhp + newLine);
        }

        var result = string.Concat(lines);
        if (result == text)
            return false;

        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        if (File.Exists(FilePath))
        {
            Directory.CreateDirectory(backupDirectory);
            var stamp = (time ?? TimeProvider.System).GetLocalNow().ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            File.Copy(FilePath, Path.Combine(backupDirectory, $"CustomPluginInclude-{stamp}.txt"), overwrite: true);
        }

        var temp = FilePath + ".yakui-tmp";
        File.WriteAllBytes(temp, [.. bom ? Encoding.UTF8.GetPreamble() : [], .. Strict.GetBytes(result)]);
        File.Move(temp, FilePath, overwrite: true);
        return true;
    }

    private (string Text, bool Bom) Read()
    {
        if (!File.Exists(FilePath))
            return ("", false);
        var bytes = File.ReadAllBytes(FilePath);
        var skip = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
        try
        {
            return (Strict.GetString(bytes, skip, bytes.Length - skip), skip > 0);
        }
        catch (DecoderFallbackException e)
        {
            throw new IOException(FilePath + ": UTF-8", e); // неизвестная кодировка — не трогать
        }
    }

    /// <summary>Строки вместе с их концами.</summary>
    private static List<string> Lines(string text)
    {
        var result = new List<string>();
        for (var start = 0; start < text.Length;)
        {
            var i = text.IndexOf('\n', start);
            var end = i >= 0 ? i + 1 : text.Length;
            result.Add(text[start..end]);
            start = end;
        }

        return result;
    }

    private static bool Same(string line, string rhp) => line.Trim().Equals(rhp.Trim(), StringComparison.OrdinalIgnoreCase);
}
