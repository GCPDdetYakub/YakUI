using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using YakUI.App.Services;
using YakUI.App.ViewModels;
using YakUI.App.Views;
using YakUI.Core.Logging;

namespace YakUI.App;

/// <summary>
/// Главное окно и смена языка (FR-82). 0.4.17: процесс и сервисы остаются, пересоздаётся только окно; новое показывается
/// раньше, чем закрывается старое, — окно не может пропасть.
/// </summary>
internal sealed class MainWindowController(AppHost host, Action<MainWindow> setMain)
{
    public MainWindow? Window { get; private set; }

    /// <summary>Число смен языка за сеанс (для тестов).</summary>
    internal int Switches { get; private set; }

    public void Open()
    {
        var vm = host.Get<MainWindowViewModel>();
        var window = Create(vm, null);
        Window = window;
        setMain(window);
        host.Start();
    }

    /// <summary>Повторные щелчки, пока смена ещё не выполнена, выполняются один раз: язык берётся текущий.</summary>
    internal void SwitchLanguage(MainWindow from)
    {
        if (!ReferenceEquals(Window, from) || from.DataContext is not MainWindowViewModel oldVm)
            return;
        var screen = oldVm.SelectedScreen.Kind;
        MainWindow window;
        try
        {
            var vm = host.BeginLanguage();
            window = Create(vm, from);
            window.Show();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            host.CancelLanguage();
            host.Get<IAppLog>().Error($"Смена языка: {e.Message}", e);
            return; // прежнее окно остаётся рабочим
        }

        Window = window;
        setMain(window);
        host.CompleteLanguage();
        Switches++;
        if (window.DataContext is MainWindowViewModel now && now.Screens.FirstOrDefault(s => s.Kind == screen) is { } same)
            now.SelectedScreen = same;
        from.Close();
    }

    private MainWindow Create(MainWindowViewModel vm, MainWindow? previous)
    {
        var window = new MainWindow { DataContext = vm };
        if (previous is not null)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = previous.Position;
            window.Width = previous.Width;
            window.Height = previous.Height;
            window.WindowState = previous.WindowState;
        }
        else
        {
            RestoreGeometry(window, host.Get<YakUI.Core.Settings.AppSettings>().Window); // FR-110h
        }

        // FR-110h: размер и положение в обычном состоянии запоминаются (развёрнутое — признак и прежние границы).
        var normal = new PixelRect(window.Position, PixelSize.FromSize(new Size(window.Width, window.Height), 1));
        void Track()
        {
            if (window.WindowState == WindowState.Normal)
                normal = new PixelRect(window.Position, PixelSize.FromSize(new Size(window.Width, window.Height), 1));
        }

        window.PositionChanged += (_, _) => Track();
        window.SizeChanged += (_, _) => Track();
        window.Closing += (_, _) =>
        {
            if (!ReferenceEquals(Window, window))
                return;
            var settings = host.Get<YakUI.Core.Settings.AppSettings>();
            settings.Window = new YakUI.Core.Settings.WindowGeometry(normal.X, normal.Y, normal.Width, normal.Height, window.WindowState == WindowState.Maximized);
            try
            {
                host.Get<YakUI.Core.Settings.SettingsStore>().Save(settings);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // настройки окна не критичны
            }
        };

        window.Activated += (_, _) =>
        {
            if (ReferenceEquals(Window, window))
                host.OnWindowActivated(); // FR-55a
        };

        // FR-89e: перед закрытием вернуть hosts из копии сеанса (один запрос UAC), затем закрыть окно.
        var hostsChecked = false;
        window.Closing += async (_, e) =>
        {
            if (hostsChecked || !ReferenceEquals(Window, window))
                return; // старое окно после смены языка — сеанс hosts продолжается в новом (FR-89f)
            e.Cancel = true;
            hostsChecked = true;
            try
            {
                await host.Get<HostsViewModel>().OnClosingAsync();
            }
            finally
            {
                window.Close();
            }
        };

        vm.LanguageSwitched = () => Dispatcher.UIThread.Post(() => SwitchLanguage(window));
        return window;
    }

    /// <summary>Сохранённые размер и положение; окно целиком вне экранов — по центру.</summary>
    private static void RestoreGeometry(Window window, YakUI.Core.Settings.WindowGeometry? g)
    {
        if (g is null || g.Width < window.MinWidth || g.Height < window.MinHeight)
            return;
        window.Width = g.Width;
        window.Height = g.Height;
        var rect = new PixelRect(g.X, g.Y, (int)g.Width, (int)g.Height);
        var visible = window.Screens.All.Any(s => s.WorkingArea.Intersects(rect) && s.WorkingArea.Intersect(rect).Width >= 100 && s.WorkingArea.Intersect(rect).Height >= 50);
        if (visible)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = new PixelPoint(g.X, g.Y);
        }

        if (g.Maximized)
            window.WindowState = WindowState.Maximized;
    }
}
