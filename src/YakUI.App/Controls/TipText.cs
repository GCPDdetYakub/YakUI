using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;

namespace YakUI.App.Controls;

/// <summary>
/// Текст всех подсказок YakUI (0.4.19): строки как есть, слова — по пробелам, путь — только после «\»; «C:\» не отрывается
/// от следующей части.
/// </summary>
public sealed class TipText : StackPanel
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<TipText, string?>(nameof(Text));

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TextProperty)
            return;
        AutomationProperties.SetName(this, Text ?? "");
        Children.Clear();
        foreach (var line in (Text ?? "").Split('\n'))
        {
            var parts = PathHint.Parts(line.TrimEnd('\r'));
            // Без пути — обычный текст; с путём — неразрывные куски.
            if (!line.Contains('\\'))
            {
                Children.Add(new TextBlock { Text = line.TrimEnd('\r'), TextWrapping = TextWrapping.Wrap });
                continue;
            }

            var row = new WrapPanel();
            foreach (var part in parts)
                row.Children.Add(new TextBlock { Text = part, TextWrapping = TextWrapping.Wrap });
            Children.Add(row);
        }
    }
}
