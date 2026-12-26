using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace YakUI.App.Controls;

/// <summary>
/// Автопрокрутка средней кнопкой мыши (FR-110d): нажать колесо — якорь в точке нажатия; чем дальше курсор от якоря
/// по вертикали, тем быстрее плавная прокрутка. Отпускание после удержания — стоп; короткий щелчок включает режим
/// «без удержания» до следующего нажатия любой кнопки.
/// </summary>
public sealed class AutoScroll
{
    /// <summary>Мёртвая зона вокруг якоря, px.</summary>
    internal const double DeadZone = 8;

    /// <summary>Нажатие короче этого — щелчок (режим без удержания).</summary>
    private static readonly TimeSpan ClickTime = TimeSpan.FromMilliseconds(300);

    private readonly ScrollViewer _scroll;
    private readonly DispatcherTimer _timer;
    private Anchor? _anchor;
    private Point _origin;
    private Point _pointer;
    private DateTime _pressedAt;
    private bool _sticky;
    private DateTime _lastTick;

    private AutoScroll(ScrollViewer scroll)
    {
        _scroll = scroll;
        // Не конструктор с обработчиком: он сразу запускает таймер — автопрокрутка шла бы без нажатия (ошибка 0.3.1).
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) => Tick();
        scroll.AddHandler(InputElement.PointerPressedEvent, OnPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        scroll.AddHandler(InputElement.PointerMovedEvent, OnMoved, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        scroll.AddHandler(InputElement.PointerReleasedEvent, OnReleased, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        scroll.PointerCaptureLost += (_, _) => { if (!_sticky) Stop(); };
        scroll.DetachedFromVisualTree += (_, _) => Stop();
    }

    /// <summary>Подключить автопрокрутку к области прокрутки.</summary>
    public static void Attach(ScrollViewer? scroll)
    {
        if (scroll is not null)
            _ = new AutoScroll(scroll);
    }

    /// <summary>Скорость прокрутки, px/с, при смещении курсора от якоря на <paramref name="distance"/> px.</summary>
    internal static double Speed(double distance)
    {
        var d = Math.Abs(distance) - DeadZone;
        if (d <= 0)
            return 0;
        return Math.Sign(distance) * Math.Min(6000, d * 8 + d * d * 0.05);
    }

    internal bool IsActive => _timer.IsEnabled;

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (IsActive)
        {
            Stop(); // повторное нажатие — остановка
            e.Handled = true;
            return;
        }

        if (!e.GetCurrentPoint(_scroll).Properties.IsMiddleButtonPressed)
            return;
        _origin = _pointer = e.GetPosition(_scroll);
        _pressedAt = DateTime.UtcNow;
        _sticky = false;
        e.Pointer.Capture(_scroll);
        ShowAnchor();
        _lastTick = DateTime.UtcNow;
        _timer.Start();
        e.Handled = true;
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (IsActive)
            _pointer = e.GetPosition(_scroll);
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!IsActive || e.InitialPressMouseButton != MouseButton.Middle)
            return;
        e.Handled = true;
        if (!_sticky && DateTime.UtcNow - _pressedAt < ClickTime && Math.Abs(_pointer.Y - _origin.Y) <= DeadZone)
        {
            _sticky = true; // короткий щелчок — прокрутка без удержания до следующего нажатия
            e.Pointer.Capture(_scroll);
            return;
        }

        Stop();
    }

    private void Tick()
    {
        var now = DateTime.UtcNow;
        var dt = Math.Min(0.1, (now - _lastTick).TotalSeconds);
        _lastTick = now;
        var dy = Speed(_pointer.Y - _origin.Y) * dt;
        if (dy == 0)
            return;
        var max = Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height);
        _scroll.Offset = new Vector(_scroll.Offset.X, Math.Clamp(_scroll.Offset.Y + dy, 0, max));
    }

    private void Stop()
    {
        _timer.Stop();
        _sticky = false;
        if (_anchor is not null)
        {
            AdornerLayer.GetAdornerLayer(_scroll)?.Children.Remove(_anchor);
            _anchor = null;
        }
    }

    private void ShowAnchor()
    {
        var layer = AdornerLayer.GetAdornerLayer(_scroll);
        if (layer is null)
            return;
        _anchor = new Anchor(_origin) { IsHitTestVisible = false };
        AdornerLayer.SetAdornedElement(_anchor, _scroll);
        layer.Children.Add(_anchor);
    }

    /// <summary>Значок-якорь: кружок со стрелками вверх и вниз.</summary>
    private sealed class Anchor(Point at) : Control
    {
        public override void Render(DrawingContext context)
        {
            var accent = this.TryFindResource("Accent", ActualThemeVariant, out var a) && a is IBrush ab ? ab : Brushes.OrangeRed;
            var bg = this.TryFindResource("Surface", ActualThemeVariant, out var s) && s is IBrush sb ? sb : Brushes.White;
            var pen = new Pen(accent, 1.5);
            context.DrawEllipse(bg, pen, at, 14, 14);
            context.DrawEllipse(accent, null, at, 2, 2);
            var up = new StreamGeometry();
            using (var g = up.Open())
            {
                g.BeginFigure(new Point(at.X - 4, at.Y - 5), true);
                g.LineTo(new Point(at.X, at.Y - 9));
                g.LineTo(new Point(at.X + 4, at.Y - 5));
                g.EndFigure(true);
                g.BeginFigure(new Point(at.X - 4, at.Y + 5), true);
                g.LineTo(new Point(at.X, at.Y + 9));
                g.LineTo(new Point(at.X + 4, at.Y + 5));
                g.EndFigure(true);
            }

            context.DrawGeometry(accent, null, up);
        }
    }
}
