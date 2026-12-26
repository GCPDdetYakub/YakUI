using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace YakUI.App.Services;

/// <summary>
/// 0.4.16: общий диалог YakUI по дизайн-коду (раздел 5 «Диалог»): без системной рамки, своя шапка (Inter 700 16, «×»,
/// перетаскивание), Surface, r 12, тень, поля 24/20; кнопки 40 в одну строку справа — второстепенные слева, главная
/// (Accent) крайняя справа; Esc — отмена.
/// </summary>
public static class YakDialog
{
    public static Window? Owner => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    /// <summary>Окно с телом и кнопками; <paramref name="buttons"/> — слева направо, главная — последней.</summary>
    public static Window Create(string title, Control body, IReadOnlyList<Button>? buttons = null, double? maxWidth = null)
    {
        var window = new Window
        {
            Title = title,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SystemDecorations = SystemDecorations.None,
            Background = Brushes.Transparent,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
        };
        if (maxWidth is { } mw)
            window.MaxWidth = mw + 2 * 16;

        var content = new DockPanel { Margin = new Thickness(24, 20, 24, 20) };
        if (buttons is { Count: > 0 })
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            foreach (var b in buttons)
            {
                b.MinWidth = Math.Max(b.MinWidth, 100);
                b.MinHeight = 40;
                row.Children.Add(b);
            }

            DockPanel.SetDock(row, Dock.Bottom);
            content.Children.Add(row);
        }

        content.Children.Add(body);
        Decorate(window, title, content);
        return window;
    }

    /// <summary>Своя шапка и рамка для окна с готовым содержимым (окно установки, мастер, «Открыть список»).</summary>
    public static void Decorate(Window window, string title, Control content)
    {
        window.SystemDecorations = SystemDecorations.None;
        window.Background = Brushes.Transparent;
        window.TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        window.ShowInTaskbar = false;

        var caption = new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, Name = "DialogTitle" };
        var close = new Button { Content = "✕", Classes = { "chromeClose" }, Width = 32, Height = 32, MinHeight = 32, MinWidth = 32, Padding = new Thickness(0), Name = "DialogClose",
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        close.Click += (_, _) => window.Close();
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(24, 16, 12, 0), Background = Brushes.Transparent };
        header.Children.Add(caption);
        Grid.SetColumn(close, 1);
        header.Children.Add(close);
        header.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(header).Properties.IsLeftButtonPressed)
                window.BeginMoveDrag(e);
        };

        var layout = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        layout.Children.Add(content);

        var frame = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(16), // место под тень
            BoxShadow = BoxShadows.Parse("0 8 24 0 #33000000"),
            ClipToBounds = true,
            Child = layout,
        };
        frame[!Border.BackgroundProperty] = window.GetResourceObservable("Surface").ToBinding();
        frame[!Border.BorderBrushProperty] = window.GetResourceObservable("Line").ToBinding();
        window.Content = frame;

        // Esc — отмена (закрыть без результата).
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                window.Close();
            }
        };
    }

    /// <summary>Модально над главным окном (или просто показать, если его нет).</summary>
    public static async Task ShowAsync(Window window)
    {
        if (Owner is { } owner)
            await window.ShowDialog(owner);
        else
            window.Show();
    }
}
