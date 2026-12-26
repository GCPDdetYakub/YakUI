using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using YakUI.App.Services;

namespace YakUI.App.Controls;

/// <summary>
/// Текст с путём внутри (0.4.18): обычные слова переносятся по пробелам, путь — только после «\» («C:» не отрывается,
/// пробелы в именах папок не разрывают строку).
/// </summary>
public sealed class PathHint : WrapPanel
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<PathHint, string?>(nameof(Text));

    /// <summary>Путь, который встречается в <see cref="Text"/>; null — путей нет.</summary>
    public static readonly StyledProperty<string?> PathProperty = AvaloniaProperty.Register<PathHint, string?>(nameof(Path));

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public string? Path
    {
        get => GetValue(PathProperty);
        set => SetValue(PathProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TextProperty && change.Property != PathProperty)
            return;
        AutomationProperties.SetName(this, Text ?? "");
        Children.Clear();
        foreach (var part in Parts(Text ?? "", Path))
        {
            var block = new TextBlock { Text = part, FontSize = 12, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            block.Classes.Add("muted");
            Children.Add(block);
        }
    }

    /// <summary>Неразрывные куски: слова с пробелом на конце и части пути, каждая кончается «\».</summary>
    internal static IReadOnlyList<string> Parts(string text, string? path)
    {
        var at = string.IsNullOrEmpty(path) ? -1 : text.IndexOf(path, StringComparison.Ordinal);
        if (at < 0)
            return Words(text);
        // Знак сразу за путём («…\LunchBox,») остаётся с ним на одной строке.
        var tail = text[(at + path!.Length)..];
        var space = tail.IndexOf(' ', StringComparison.Ordinal);
        var glued = space < 0 ? tail : tail[..(space + 1)];
        return [.. Words(text[..at]), .. AvaloniaDialogService.Segments(path + glued), .. Words(tail[glued.Length..])];
    }

    /// <summary>
    /// Строка подсказки без указания, где в ней путь (0.4.19): путь — от «C:\», «\\» или «%ИМЯ%\» до конца строки.
    /// </summary>
    internal static IReadOnlyList<string> Parts(string line)
    {
        var m = System.Text.RegularExpressions.Regex.Match(line, @"(?<![A-Za-z])[A-Za-z]:\\|\\\\(?=\w)|%\w+%\\");
        if (!m.Success)
            return Words(line);
        // Диск и сервер не отрываются от следующей части: «C:\Users\», «%APPDATA%\Grasshopper\».
        var segments = AvaloniaDialogService.Segments(line[(m.Index + m.Length)..]);
        return segments.Count == 0 ? [.. Words(line[..m.Index]), m.Value]
            : [.. Words(line[..m.Index]), m.Value + segments[0], .. segments.Skip(1)];
    }

    private static List<string> Words(string text)
    {
        var result = new List<string>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != ' ')
                continue;
            result.Add(text[start..(i + 1)]);
            start = i + 1;
        }

        if (start < text.Length)
            result.Add(text[start..]);
        return result;
    }
}
