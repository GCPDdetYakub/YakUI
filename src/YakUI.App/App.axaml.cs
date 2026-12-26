using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using YakUI.App.Services;

namespace YakUI.App;

public sealed class App : Application
{
    private AppHost? _host;
    private MainWindowController? _controller;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // В тестах (Avalonia.Headless) окно создаётся тестом с фейковыми сервисами.
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Exit += (_, _) =>
            {
                Program.Instance?.StopActivation(); // повторный запуск во время выхода — ждёт, а не «показывает» закрытое окно
                _host?.Dispose();
            };

            // NFR-05a: повторный запуск просит показать уже открытое окно.
            if (Program.Instance is { } instance)
                instance.ActivationRequested += () => Dispatcher.UIThread.Post(() =>
                {
                    if (_controller?.Window is { } w)
                        BringToFront(w);
                });

            _host = AppHost.Create(new AvaloniaUiDispatcher());
            _controller = new MainWindowController(_host, w => desktop.MainWindow = w);
            _controller.Open();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static void BringToFront(Window window)
    {
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Show();
        window.Activate();
        window.Topmost = true; // приём «поднять поверх» без постоянного Topmost
        window.Topmost = false;
    }
}
