using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace YakUI.App.Controls;

/// <summary>
/// Шкала A–Z справа от списка (FR-110d): при сортировке по имени — буквы на реальных местах, где начинаются пакеты на эту
/// букву (<see cref="Marks"/>); щелчок по букве — переход к первому пакету (<see cref="LetterPicked"/>). Без букв (другая
/// сортировка) — только засечки. Текущая позиция — акцентная засечка; клик и перетаскивание вне букв — доля 0…1.
/// </summary>
public sealed class AzScale : Control
{
    public static readonly StyledProperty<double> PositionProperty =
        AvaloniaProperty.Register<AzScale, double>(nameof(Position));

    public static readonly StyledProperty<int> TickCountProperty =
        AvaloniaProperty.Register<AzScale, int>(nameof(TickCount), 24);

    public static readonly StyledProperty<IReadOnlyList<AzMark>?> MarksProperty =
        AvaloniaProperty.Register<AzScale, IReadOnlyList<AzMark>?>(nameof(Marks));

    static AzScale()
    {
        AffectsRender<AzScale>(PositionProperty, TickCountProperty, MarksProperty);
        FocusableProperty.OverrideDefaultValue<AzScale>(false);
    }

    public AzScale()
    {
        Cursor = new Cursor(StandardCursorType.Hand);
        Width = 24;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    /// <summary>Текущая позиция 0…1 (доля прокрутки).</summary>
    public double Position
    {
        get => GetValue(PositionProperty);
        set => SetValue(PositionProperty, value);
    }

    public int TickCount
    {
        get => GetValue(TickCountProperty);
        set => SetValue(TickCountProperty, value);
    }

    /// <summary>Буквы на шкале; null или пусто — букв нет.</summary>
    public IReadOnlyList<AzMark>? Marks
    {
        get => GetValue(MarksProperty);
        set => SetValue(MarksProperty, value);
    }

    /// <summary>Пользователь указал позицию на шкале (клик или перетаскивание вне букв).</summary>
    public event Action<double>? Scrubbed;

    /// <summary>Щелчок по букве — индекс первого пакета на неё.</summary>
    public event Action<int>? LetterPicked;

    private const double LabelHeight = 14;
    private const double Pad = 4;

    private bool _dragging;

    /// <summary>Доля 0…1 для точки по вертикали.</summary>
    public double FractionAt(double y)
    {
        var top = Pad;
        var bottom = Bounds.Height - Pad;
        return bottom <= top ? 0 : Math.Clamp((y - top) / (bottom - top), 0, 1);
    }

    /// <summary>Верх подписи буквы с этой долей (подписи не выходят за края).</summary>
    private double LabelTop(double fraction) =>
        Math.Clamp(Pad + (Bounds.Height - 2 * Pad) * fraction - LabelHeight / 2, 0, Math.Max(0, Bounds.Height - LabelHeight));

    /// <summary>Видимые буквы: подпись не налезает на предыдущую.</summary>
    internal IReadOnlyList<(AzMark Mark, double Top)> VisibleMarks()
    {
        var result = new List<(AzMark, double)>();
        var last = double.NegativeInfinity;
        foreach (var m in Marks ?? [])
        {
            var top = LabelTop(m.Fraction);
            if (top < last + LabelHeight)
                continue;
            result.Add((m, top));
            last = top;
        }

        return result;
    }

    /// <summary>Буква под точкой; null — нет.</summary>
    public AzMark? MarkAt(double y)
    {
        foreach (var (m, top) in VisibleMarks())
        {
            if (y >= top - 1 && y <= top + LabelHeight + 1)
                return m;
        }

        return null;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        e.Handled = true;
        var y = e.GetPosition(this).Y;
        if (MarkAt(y) is { } mark)
        {
            LetterPicked?.Invoke(mark.Index);
            return;
        }

        _dragging = true;
        e.Pointer.Capture(this);
        Report(y);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging)
            Report(e.GetPosition(this).Y);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragging = false;
        e.Pointer.Capture(null);
    }

    private void Report(double y)
    {
        var f = FractionAt(y);
        Position = f;
        Scrubbed?.Invoke(f);
    }

    public override void Render(DrawingContext context)
    {
        var text2 = Brush("Text2", Brushes.Gray);
        var tick = Brush("Tick", Brushes.LightGray);
        var accent = Brush("Accent", Brushes.OrangeRed);
        var font = this.TryFindResource("MonoFont", ActualThemeVariant, out var f) && f is FontFamily ff ? ff : FontFamily.Default;
        var typeface = new Typeface(font);

        // Прозрачный фон — чтобы ловить мышь по всей ширине.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

        var marks = VisibleMarks();
        var top = Pad;
        var bottom = Bounds.Height - Pad;
        var count = Math.Max(2, TickCount);
        var current = (int)Math.Round(Math.Clamp(Position, 0, 1) * (count - 1));
        for (var i = 0; i < count; i++)
        {
            var y = top + (bottom - top) * i / (count - 1);
            if (i != current && marks.Any(m => y >= m.Top - 1 && y <= m.Top + LabelHeight + 1))
                continue; // засечка не перечёркивает букву
            var w = i == current ? 16 : i % 5 == 0 ? 12 : 8;
            var x = (Bounds.Width - w) / 2;
            context.FillRectangle(i == current ? accent : tick, new Rect(x, Math.Round(y), w, 1));
        }

        foreach (var (m, labelTop) in marks)
        {
            var ft = new FormattedText(m.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 11, text2);
            context.DrawText(ft, new Point((Bounds.Width - ft.Width) / 2, labelTop + (LabelHeight - ft.Height) / 2));
        }
    }

    /// <summary>Прокрутить список так, чтобы элемент с индексом оказался вверху.</summary>
    public static void ScrollToTop(ListBox list, ScrollViewer? sv, int index)
    {
        if (index < 0 || index >= list.ItemCount)
            return;
        list.ScrollIntoView(index);
        list.UpdateLayout();
        if (sv is not null && list.ContainerFromIndex(index) is Control c && c.TranslatePoint(new Point(0, 0), sv) is { } p)
            sv.Offset = new Vector(sv.Offset.X, Math.Clamp(sv.Offset.Y + p.Y, 0, Math.Max(0, sv.Extent.Height - sv.Viewport.Height)));
    }

    private IBrush Brush(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush b ? b : fallback;
}
