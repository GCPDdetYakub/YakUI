using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace YakUI.App.Controls;

/// <summary>
/// Название и пометки строки таблицы (FR-110g, п. 11): первый элемент сжимается (многоточие), остальные стоят сразу за ним
/// и видны всегда.
/// </summary>
public sealed class NameCell : Panel
{
    private const double Gap = 8;

    protected override Size MeasureOverride(Size availableSize)
    {
        double rest = 0, height = 0;
        foreach (var c in Children.Skip(1))
        {
            c.Measure(Size.Infinity);
            rest += c.DesiredSize.Width > 0 ? c.DesiredSize.Width + Gap : 0;
            height = Math.Max(height, c.DesiredSize.Height);
        }

        if (Children.Count == 0)
            return default;
        Children[0].Measure(new Size(Math.Max(0, availableSize.Width - rest), availableSize.Height));
        return new Size(Children[0].DesiredSize.Width + rest, Math.Max(height, Children[0].DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0;
        foreach (var c in Children)
        {
            var w = c.DesiredSize.Width;
            c.Arrange(new Rect(x, 0, w, finalSize.Height));
            x += w > 0 ? w + Gap : 0;
        }

        return finalSize;
    }
}

/// <summary>Ширина самого длинного значения столбца — по всем строкам, а не только по показанным (список виртуализирован).</summary>
public static class TextWidth
{
    public static double Max(Control host, IEnumerable<string?> values, string fontKey, double size)
    {
        var font = host.TryFindResource(fontKey, host.ActualThemeVariant, out var f) && f is FontFamily ff ? ff : FontFamily.Default;
        var typeface = new Typeface(font);
        // Самые длинные по числу знаков: у моноширинного шрифта этого достаточно, у обычного — запас в 12 значений.
        return values.OfType<string>().Where(v => v.Length > 0).Distinct(StringComparer.Ordinal).OrderByDescending(v => v.Length).Take(12)
            .Select(v => new FormattedText(v, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, Brushes.Black).Width)
            .DefaultIfEmpty(0).Max();
    }
}
