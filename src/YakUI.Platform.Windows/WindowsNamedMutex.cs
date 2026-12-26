namespace YakUI.Platform.Windows;

/// <summary>
/// Именованный мьютекс Windows (FR-57b): мьютекс принадлежит потоку, а операции YakUI асинхронные — поэтому его держит
/// отдельный поток: берёт, ждёт освобождения и отпускает сам. null — не дождались за отведённое время.
/// </summary>
public static class WindowsNamedMutex
{
    public static IDisposable? Acquire(string name, TimeSpan timeout)
    {
        var acquired = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var ok = false;
        var thread = new Thread(() =>
        {
            using var mutex = new Mutex(false, name);
            try
            {
                try
                {
                    ok = mutex.WaitOne(timeout);
                }
                catch (AbandonedMutexException)
                {
                    ok = true; // прежний владелец завершился, не отпустив, — мьютекс наш
                }

                acquired.Set();
                if (!ok)
                    return;
                release.Wait();
                mutex.ReleaseMutex();
            }
            finally
            {
                acquired.Set();
            }
        }) { IsBackground = true, Name = "RIR mutex" };
        thread.Start();
        acquired.Wait();
        return ok ? new Holder(release, thread) : null;
    }

    private sealed class Holder(ManualResetEventSlim release, Thread thread) : IDisposable
    {
        public void Dispose()
        {
            release.Set();
            thread.Join(TimeSpan.FromSeconds(5));
        }
    }
}
