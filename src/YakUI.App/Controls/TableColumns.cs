using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace YakUI.App.Controls;

/// <summary>
/// Ширины столбцов одной таблицы (FR-110g, п. 4 и 6): пиксели всех столбцов, кроме последнего (он занимает остаток).
/// Общие для заголовка и всех строк таблицы; сохраняются в настройках по ключу таблицы.
/// </summary>
public sealed class ColumnLayout
{
    private readonly List<WeakReference<Grid>> _rows = [];

    internal ColumnLayout(string key, double[]? saved)
    {
        Key = key;
        Widths = saved;
    }

    public string Key { get; }

    // ---- 0.4.17 (FR-110g, п. 10): столбцы по содержимому, столбец 0 (название) занимает остаток ----

    /// <summary>Ширина самого длинного значения столбца среди всех строк; задана — таблица «по содержимому».</summary>
    internal Func<int, double>? Content { get; set; }

    /// <summary>Ширины, заданные пользователем; 0 — столбец по содержимому.</summary>
    internal double[] User { get; private set; } = [];

    private double[] _auto = [];

    internal bool IsFit { get; private set; }

    internal void StartFit(int columns)
    {
        IsFit = true;
        User = Widths is { } saved && saved.Length == columns ? (double[])saved.Clone() : new double[columns];
        User[0] = 0;
        Widths = null;
    }

    /// <summary>Измерить содержимое заново; без <paramref name="fresh"/> столбцы только расширяются (не прыгают при поиске).</summary>
    internal void Refit(Grid header, bool fresh)
    {
        if (!IsFit)
            return;
        var n = header.ColumnDefinitions.Count;
        var next = new double[n];
        for (var i = 1; i < n; i++)
        {
            var content = Content?.Invoke(i) ?? 0;
            next[i] = Math.Ceiling(Math.Max(TableColumns.MinWidth(header, i), content > 0 ? content + TableColumns.CellPadding : 0));
            if (!fresh && _auto.Length == n)
                next[i] = Math.Max(next[i], _auto[i]);
        }

        _auto = next;
        Arrange(header);
    }

    /// <summary>Столбцы, которые прячутся в узком окне, по порядку (FR-110g, п. 10).</summary>
    internal IReadOnlyList<int> HideOrder { get; set; } = [];

    private HashSet<int> _hidden = [];

    /// <summary>Спрятанные сейчас столбцы: их сведения — в подсказке строки.</summary>
    internal IReadOnlySet<int> Hidden => _hidden;

    /// <summary>
    /// Ширины под окно (FR-110g, п. 10): сначала сжимается название, потом самые широкие из остальных, но не уже своего
    /// заголовка; не помещается и так — столбцы прячутся по <see cref="HideOrder"/>.
    /// </summary>
    internal void Arrange(Grid header)
    {
        var n = header.ColumnDefinitions.Count;
        var width = header.Bounds.Width;
        if (_auto.Length != n || width <= 0)
            return;
        var low = new double[n];
        var want = new double[n];
        for (var i = 1; i < n; i++)
        {
            low[i] = Math.Ceiling(TableColumns.MinWidth(header, i));
            want[i] = Math.Max(low[i], User[i] > 0 ? User[i] : _auto[i]);
        }

        var hidden = new HashSet<int>();
        foreach (var column in HideOrder)
        {
            if (low.Sum() <= width - TableColumns.NameStartWidth)
                break;
            hidden.Add(column);
            low[column] = want[column] = 0;
        }

        var w = (double[])want.Clone();
        var room = Math.Max(width - TableColumns.NameMinWidth(width), Math.Min(low.Sum(), width - TableColumns.NameStartWidth));
        if (w.Sum() > room)
        {
            // Общий потолок ширины: узкие столбцы остаются по содержимому, ужимаются самые широкие.
            double from = 0, to = w.Max();
            for (var step = 0; step < 40; step++)
            {
                var cap = (from + to) / 2;
                if (w.Select((x, i) => Math.Max(low[i], Math.Min(x, cap))).Sum() > room)
                    to = cap;
                else
                    from = cap;
            }

            for (var i = 1; i < n; i++)
                w[i] = Math.Floor(Math.Max(low[i], Math.Min(w[i], from)) + 0.001);
        }

        w[0] = Math.Max(0, width - w.Sum());
        if (Widths is { } old && old.SequenceEqual(w) && _hidden.SetEquals(hidden))
            return;
        Widths = w;
        _hidden = hidden;
        Changed?.Invoke();
    }

    /// <summary>Пользователь задал ширину (0 — вернуть «по содержимому»).</summary>
    internal void SetUser(Grid header, bool save, params (int Column, double Width)[] changes)
    {
        foreach (var (column, width) in changes)
            if (column > 0 && column < User.Length)
                User[column] = width;
        Arrange(header);
        if (save)
            TableColumns.Save?.Invoke(Key, (double[])User.Clone());
    }

    /// <summary>null — ещё не заданы (берутся из разметки при первом показе заголовка).</summary>
    public double[]? Widths { get; private set; }

    public event Action? Changed;

    internal void Init(double[] widths)
    {
        Widths ??= widths;
        Changed?.Invoke();
    }

    internal void Set(double[] widths, bool save)
    {
        Widths = widths;
        Changed?.Invoke();
        if (save)
            TableColumns.Save?.Invoke(Key, widths);
    }

    internal void Register(Grid row)
    {
        lock (_rows)
        {
            _rows.RemoveAll(r => !r.TryGetTarget(out _));
            _rows.Add(new WeakReference<Grid>(row));
        }
    }

    internal void Unregister(Grid row)
    {
        lock (_rows)
            _rows.RemoveAll(r => !r.TryGetTarget(out var g) || ReferenceEquals(g, row));
    }

    /// <summary>Ширина самого длинного значения столбца среди показанных строк (двойной щелчок по границе).</summary>
    internal double Longest(int column)
    {
        var max = 0.0;
        List<Grid> rows;
        lock (_rows)
            rows = _rows.Select(r => r.TryGetTarget(out var g) ? g : null).OfType<Grid>().ToList();
        foreach (var row in rows)
        {
            foreach (var child in row.Children.OfType<Control>().Where(c => c is not Separator && Grid.GetColumn(c) == column && Grid.GetColumnSpan(c) == 1))
            {
                child.Measure(Size.Infinity);
                max = Math.Max(max, child.DesiredSize.Width);
            }
        }

        return max;
    }
}

/// <summary>Строка таблицы «по содержимому»: сведения спрятанных столбцов показывает её подсказка (FR-110g, п. 10).</summary>
public interface IColumnTips
{
    void SetHiddenColumns(IReadOnlySet<int> columns);
}

/// <summary>
/// Перетаскиваемые столбцы во всех таблицах (FR-110g): <c>TableColumns.Key="catalog"</c> на сетке заголовка
/// (с <c>TableColumns.IsHeader="True"</c>) и на сетке каждой строки. Меняются только два соседних столбца (один шире, другой
/// уже на столько же), остальные на месте; ни один не уже своего заголовка; захват ±4 px; двойной щелчок — по самому
/// длинному значению.
/// </summary>
public static class TableColumns
{
    /// <summary>Зона захвата границы, px.</summary>
    public const double GripHalfWidth = 4;

    internal const double CellPadding = 12;

    /// <summary>
    /// Уже столбец названия не сжимается (иначе от названия не остаётся ничего): дальше ужимается самый широкий из
    /// остальных столбцов — обычно единственная очень длинная версия.
    /// </summary>
    internal static double NameMinWidth(double table) => Math.Min(240, table * 0.45);

    /// <summary>Флажок, иконка, ★ и начало названия.</summary>
    internal const double NameStartWidth = 160;

    private static readonly Dictionary<string, ColumnLayout> Layouts = new(StringComparer.Ordinal);

    /// <summary>Сохранённые ширины (настройки); задаёт приложение.</summary>
    public static Func<string, double[]?>? Load { get; set; }

    /// <summary>Сохранить ширины (настройки); задаёт приложение.</summary>
    public static Action<string, double[]>? Save { get; set; }

    public static readonly AttachedProperty<string?> KeyProperty =
        AvaloniaProperty.RegisterAttached<Grid, string?>("Key", typeof(TableColumns));

    public static readonly AttachedProperty<bool> IsHeaderProperty =
        AvaloniaProperty.RegisterAttached<Grid, bool>("IsHeader", typeof(TableColumns));

    /// <summary>
    /// 0.4.17: таблица «по содержимому» (список каталога и «Установленных»). <paramref name="content"/> — ширина самого
    /// длинного значения столбца; вызывать до показа, затем <see cref="Refit"/> при открытии и при смене строк.
    /// </summary>
    public static void Fit(Grid header, string key, Func<int, double> content, params int[] hideOrder)
    {
        var layout = For(key);
        if (!layout.IsFit)
            layout.StartFit(header.ColumnDefinitions.Count);
        layout.Content = content;
        layout.HideOrder = hideOrder;
    }

    public static void Refit(Grid header, bool fresh)
    {
        if (GetKey(header) is { } key)
            For(key).Refit(header, fresh);
    }

    public static string? GetKey(Grid g) => g.GetValue(KeyProperty);

    public static void SetKey(Grid g, string? value) => g.SetValue(KeyProperty, value);

    public static bool GetIsHeader(Grid g) => g.GetValue(IsHeaderProperty);

    public static void SetIsHeader(Grid g, bool value) => g.SetValue(IsHeaderProperty, value);

    public static ColumnLayout For(string key)
    {
        lock (Layouts)
        {
            if (!Layouts.TryGetValue(key, out var layout))
                Layouts[key] = layout = new ColumnLayout(key, Load?.Invoke(key));
            return layout;
        }
    }

    static TableColumns()
    {
        KeyProperty.Changed.AddClassHandler<Grid>((grid, e) =>
        {
            if (e.NewValue is string key)
                Attach(grid, For(key));
        });
    }

    private static readonly AttachedProperty<ColumnLayout?> AttachedLayoutProperty =
        AvaloniaProperty.RegisterAttached<Grid, ColumnLayout?>("AttachedLayout", typeof(TableColumns));

    private static void Attach(Grid grid, ColumnLayout layout)
    {
        // Ключ мог прийти привязкой уже после показа (строки «Установленных»): одна подписка на сетку.
        if (ReferenceEquals(grid.GetValue(AttachedLayoutProperty), layout))
            return;
        grid.SetValue(AttachedLayoutProperty, layout);
        AddSeparators(grid);
        void Apply() => ApplyWidths(grid, layout);
        grid.SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5)
                Apply();
        };
        grid.AttachedToVisualTree += (_, _) =>
        {
            layout.Changed += Apply;
            if (!GetIsHeader(grid))
                layout.Register(grid);
            Apply();
        };
        grid.DetachedFromVisualTree += (_, _) =>
        {
            layout.Changed -= Apply;
            layout.Unregister(grid);
        };

        if (grid.IsAttachedToVisualTree())
        {
            layout.Changed += Apply;
            if (!GetIsHeader(grid))
                layout.Register(grid);
            Apply();
        }

        // Подсказка строки узнаёт о спрятанных столбцах до показа (строки переиспользуются — данные могли смениться).
        grid.PointerEntered += (_, _) =>
        {
            if (layout.IsFit && grid.DataContext is IColumnTips tips)
                tips.SetHiddenColumns(layout.Hidden);
        };

        if (GetIsHeader(grid))
            HookHeader(grid, layout);
        else
            grid.PropertyChanged += (_, e) =>
            {
                if (e.Property == IsHeaderProperty && e.NewValue is true)
                    HookHeader(grid, layout);
            };
    }

    /// <summary>Вертикальный разделитель столбцов (FR-110h, п. 13): не участвует в ширинах и мыши.</summary>
    internal sealed class Separator : Avalonia.Controls.Shapes.Rectangle
    {
    }

    /// <summary>
    /// Разделители столбцов (FR-110h, п. 13): 1 px справа от каждого столбца, кроме последнего, на всю высоту сетки;
    /// в заголовке — Line, в строках — LineSoft. Видно, где менять ширину.
    /// </summary>
    private static void AddSeparators(Grid grid)
    {
        if (grid.Children.OfType<Separator>().Any())
            return;
        var rows = Math.Max(1, grid.RowDefinitions.Count);
        for (var i = 0; i < grid.ColumnDefinitions.Count - 1; i++)
        {
            var line = new Separator
            {
                Width = 1,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
                IsHitTestVisible = false,
            };
            Grid.SetColumn(line, i);
            Grid.SetRowSpan(line, rows);
            IDisposable? fill = null;
            line.AttachedToVisualTree += (_, _) =>
            {
                // IsHeader может прийти после Key: цвет выбирается при показе.
                fill?.Dispose();
                fill = line.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, line.GetResourceObservable(GetIsHeader(grid) ? "Line" : "LineSoft"));
            };
            grid.Children.Add(line);
        }
    }

    /// <summary>
    /// Пиксели всех столбцов, кроме последнего; последний — остаток. Таблица уже суммы — столбцы ужимаются пропорционально
    /// (запомненные ширины не меняются), чтобы последний столбец не уходил за край.
    /// </summary>
    private static void ApplyWidths(Grid grid, ColumnLayout layout)
    {
        if (layout.Widths is not { } widths || grid.ColumnDefinitions.Count != widths.Length)
            return;
        if (layout.IsFit)
        {
            for (var i = 0; i < widths.Length; i++)
            {
                var fit = i == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(widths[i]);
                if (grid.ColumnDefinitions[i].Width != fit)
                    grid.ColumnDefinitions[i].Width = fit;
            }

            // Спрятанный столбец: ширина 0, содержимое не видно и не ловит мышь, лишний разделитель убран.
            foreach (var child in grid.Children)
            {
                var column = Grid.GetColumn(child);
                var visible = !layout.Hidden.Contains(column);
                if (child is Separator)
                {
                    child.IsVisible = visible && Enumerable.Range(column + 1, widths.Length - column - 1).Any(k => !layout.Hidden.Contains(k));
                }
                else if (column > 0)
                {
                    child.Opacity = visible ? 1 : 0;
                    // Отступ занял бы место и в столбце нулевой ширины — заголовки разошлись бы со строками.
                    if (!visible && child.GetValue(HiddenMarginProperty) is null)
                    {
                        child.SetValue(HiddenMarginProperty, child.Margin);
                        child.Margin = default;
                    }
                    else if (visible && child.GetValue(HiddenMarginProperty) is { } margin)
                    {
                        child.Margin = margin;
                        child.SetValue(HiddenMarginProperty, null);
                    }

                    child.IsHitTestVisible = visible;
                }
            }

            return;
        }

        var fixedSum = widths.Take(widths.Length - 1).Sum();
        var available = grid.Bounds.Width - 48; // последнему — хотя бы немного места
        var scale = grid.Bounds.Width > 0 && fixedSum > available && available > 0 ? available / fixedSum : 1;
        for (var i = 0; i < widths.Length; i++)
        {
            var target = i == widths.Length - 1 ? new GridLength(1, GridUnitType.Star) : new GridLength(Math.Floor(widths[i] * scale));
            if (grid.ColumnDefinitions[i].Width != target)
                grid.ColumnDefinitions[i].Width = target;
        }
    }

    /// <summary>Отступ ячейки спрятанного столбца — возвращается, когда столбец снова виден.</summary>
    private static readonly AttachedProperty<Thickness?> HiddenMarginProperty =
        AvaloniaProperty.RegisterAttached<Control, Thickness?>("HiddenMargin", typeof(TableColumns));

    private static readonly AttachedProperty<bool> HookedProperty =
        AvaloniaProperty.RegisterAttached<Grid, bool>("Hooked", typeof(TableColumns));

    private static void HookHeader(Grid header, ColumnLayout layout)
    {
        if (header.GetValue(HookedProperty))
            return;
        header.SetValue(HookedProperty, true);
        header.Background ??= Avalonia.Media.Brushes.Transparent; // ловить мышь между надписями

        header.SizeChanged += (_, e) =>
        {
            if (layout.IsFit && Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5)
                layout.Arrange(header);
        };

        // Первый показ: ширины из разметки (пиксели фактической раскладки).
        header.LayoutUpdated += (_, _) =>
        {
            if (!layout.IsFit && layout.Widths is null && header.ColumnDefinitions.Count > 1 && header.Bounds.Width > 0)
                layout.Init(header.ColumnDefinitions.Select(c => c.ActualWidth).ToArray());
        };

        int dragging = -1;
        double startX = 0, startLeft = 0, startRight = 0;

        header.PointerMoved += (_, e) =>
        {
            var x = e.GetPosition(header).X;
            if (dragging >= 0 && layout.Widths is { } w)
            {
                var (left, right) = Clamp(header, dragging, startLeft, startRight, x - startX);
                if (layout.IsFit)
                {
                    layout.SetUser(header, false, (dragging, left), (dragging + 1, right));
                    e.Handled = true;
                    return;
                }

                var next = (double[])w.Clone();
                next[dragging] = left;
                if (dragging + 1 < next.Length - 1)
                    next[dragging + 1] = right; // последний столбец — остаток, его ширину не храним
                layout.Set(next, save: false);
                e.Handled = true;
                return;
            }

            header.Cursor = Boundary(header, x) >= 0 ? new Cursor(StandardCursorType.SizeWestEast) : Cursor.Default;
        };

        header.PointerPressed += (_, e) =>
        {
            var x = e.GetPosition(header).X;
            var i = Boundary(header, x);
            if (i < 0 || layout.Widths is null || !e.GetCurrentPoint(header).Properties.IsLeftButtonPressed)
                return;
            e.Handled = true;
            if (e.ClickCount == 2)
            {
                // «По содержимому» снова: перетаскивание меняет двух соседей — двойной щелчок возвращает обоих.
                if (layout.IsFit)
                    layout.SetUser(header, true, (i, 0), (i + 1, 0));
                else
                    AutoFit(header, layout, i);
                return;
            }

            dragging = i;
            startX = x;
            startLeft = header.ColumnDefinitions[i].ActualWidth;
            startRight = header.ColumnDefinitions[i + 1].ActualWidth;
            e.Pointer.Capture(header);
        };

        header.PointerReleased += (_, e) =>
        {
            if (dragging < 0)
                return;
            dragging = -1;
            e.Pointer.Capture(null);
            if (layout.IsFit)
                layout.SetUser(header, true);
            else if (layout.Widths is { } w)
                layout.Set(w, save: true);
        };
    }

    /// <summary>Номер границы под курсором (справа от столбца i, ±4 px); -1 — нет.</summary>
    internal static int Boundary(Grid header, double x)
    {
        var edge = 0.0;
        for (var i = 0; i < header.ColumnDefinitions.Count - 1; i++)
        {
            edge += header.ColumnDefinitions[i].ActualWidth;
            if (header.ColumnDefinitions[i + 1].ActualWidth <= 0)
                continue; // справа спрятанный столбец — границы нет
            if (Math.Abs(x - edge) <= GripHalfWidth)
                return i;
        }

        return -1;
    }

    /// <summary>Меняются только столбцы i и i+1: сумма постоянна, ни один не уже своего заголовка.</summary>
    internal static (double Left, double Right) Clamp(Grid header, int i, double left, double right, double delta)
    {
        var minLeft = MinWidth(header, i);
        var minRight = MinWidth(header, i + 1);
        delta = Math.Max(delta, minLeft - left);
        delta = Math.Min(delta, right - minRight);
        return (left + delta, right - delta);
    }

    /// <summary>Не уже заголовка: ширина надписи столбца с отступами.</summary>
    internal static double MinWidth(Grid header, int column)
    {
        var label = header.Children.OfType<Control>().FirstOrDefault(c => c is not Separator && Grid.GetColumn(c) == column);
        if (label is null)
            return 24;
        label.Measure(Size.Infinity);
        return Math.Max(24, label.DesiredSize.Width + CellPadding);
    }

    /// <summary>Двойной щелчок: столбец i — по самому длинному значению; разница берётся у соседа справа (не уже его заголовка).</summary>
    private static void AutoFit(Grid header, ColumnLayout layout, int i)
    {
        if (layout.Widths is not { } w)
            return;
        var want = Math.Max(MinWidth(header, i), layout.Longest(i) + CellPadding);
        var left = header.ColumnDefinitions[i].ActualWidth;
        var right = header.ColumnDefinitions[i + 1].ActualWidth;
        var (newLeft, newRight) = Clamp(header, i, left, right, want - left);
        var next = (double[])w.Clone();
        next[i] = newLeft;
        if (i + 1 < next.Length - 1)
            next[i + 1] = newRight;
        layout.Set(next, save: true);
    }
}
