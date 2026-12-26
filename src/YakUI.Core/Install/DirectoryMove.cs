namespace YakUI.Core.Install;

/// <summary>
/// 0.4.24: переименование папки пакета. Windows отказывает, пока внутри открыт хоть один файл, а его на доли секунды
/// открывает сам YakUI (сканирование после предыдущей операции) или антивирус. Поэтому — несколько попыток; файл занят
/// надолго — исходная ошибка, папка остаётся на месте.
/// </summary>
public static class DirectoryMove
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(50);

    public static void Run(string from, string to) => Run(() => Directory.Move(from, to), Limit);

    internal static void Run(Action move, TimeSpan limit)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                move();
                return;
            }
            catch (Exception e) when (e is (IOException and not DirectoryNotFoundException) or UnauthorizedAccessException && started.Elapsed < limit)
            {
                Thread.Sleep(Pause);
            }
        }
    }
}
