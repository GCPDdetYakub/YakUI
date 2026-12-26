using YakUI.Core.Localization;

namespace YakUI.Core.Install;

/// <summary>
/// FR-57b (3): на время своих изменений в <c>packages</c>, <c>Libraries</c>, <c>UserObjects</c> YakUI берёт мьютекс
/// <c>Local\RIR_PluginManager.DisabledPlugins</c> (его берут RIR и <c>restore.ps1</c>), ждёт до 15 с, иначе —
/// «RIR_PluginManager занят, повторите». Вложенные операции (смена версии → установка) берут его один раз.
/// </summary>
public static class RirLock
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private static readonly AsyncLocal<int> Depth = new();

    /// <summary>Платформенный захват (Windows — именованный мьютекс); null — без блокировки (тесты, другие ОС).</summary>
    public static Func<string, TimeSpan, IDisposable?>? Acquire { get; set; }

    public static IDisposable Enter()
    {
        if (Acquire is null)
            return Nothing.Instance;
        if (Depth.Value > 0)
        {
            Depth.Value++;
            return new Scope(null);
        }

        var handle = Acquire(RirJournal.MutexName, Timeout)
                     ?? throw new IOException(L.T("Rir.Busy", $"RIR_PluginManager занят, повторите."));
        Depth.Value = 1;
        return new Scope(handle);
    }

    private sealed class Scope(IDisposable? handle) : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (_done)
                return;
            _done = true;
            Depth.Value = Math.Max(0, Depth.Value - 1);
            handle?.Dispose();
        }
    }

    private sealed class Nothing : IDisposable
    {
        public static readonly Nothing Instance = new();

        public void Dispose()
        {
        }
    }
}
