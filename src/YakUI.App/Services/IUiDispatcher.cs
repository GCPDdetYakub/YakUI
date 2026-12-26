using Avalonia.Threading;

namespace YakUI.App.Services;

/// <summary>Переход в UI-поток. В тестах ViewModel подменяется синхронной реализацией.</summary>
public interface IUiDispatcher
{
    void Post(Action action);
}

public sealed class AvaloniaUiDispatcher : IUiDispatcher
{
    public void Post(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(() =>
            {
                // 0.4.17: операция, начатая до смены языка, пишет в окно уже на новом языке.
                if (System.Globalization.CultureInfo.DefaultThreadCurrentUICulture is { } culture)
                    System.Globalization.CultureInfo.CurrentUICulture = culture;
                action();
            });
    }
}

public sealed class ImmediateUiDispatcher : IUiDispatcher
{
    public void Post(Action action) => action();
}
