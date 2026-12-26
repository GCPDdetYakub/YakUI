using System.Net;

namespace YakUI.Core.Downloads;

/// <summary>
/// Автоповтор скачивания при временных сбоях сети (NFR-03), как у запросов к Yak API: до 3 повторов,
/// задержка 1, 2, 4 с. Применяется к скачиванию <c>.yak</c> и <c>yak.exe</c>; иконки и проверки файлов — без повтора.
/// </summary>
public static class TransientRetry
{
    public const int DefaultMaxRetries = 3;

    public static readonly TimeSpan DefaultInitialDelay = TimeSpan.FromSeconds(1);

    /// <summary>Задержка перед повтором номер <paramref name="attempt"/> (с нуля): 1, 2, 4 … начальных задержки.</summary>
    public static TimeSpan DelayFor(int attempt, TimeSpan initial) => TimeSpan.FromTicks(initial.Ticks << Math.Min(attempt, 10));

    /// <summary>Временный ли сбой: обрыв или таймаут сети, HTTP 408/429/5xx. Отмена пользователем — нет.</summary>
    public static bool IsTransient(Exception e, CancellationToken ct) => e switch
    {
        OperationCanceledException => !ct.IsCancellationRequested,
        HttpRequestException { StatusCode: { } code } => IsTransient(code),
        HttpRequestException => true,
        TimeoutException => true,
        IOException => true,
        _ => false,
    };

    public static bool IsTransient(HttpStatusCode code) =>
        code is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)code >= 500;

    /// <summary>
    /// Выполнить <paramref name="action"/>, повторяя при временных сбоях. <paramref name="onRetry"/> — номер повтора
    /// (с единицы) и причина, для лога и журнала.
    /// </summary>
    public static async Task<T> RunAsync<T>(
        Func<CancellationToken, Task<T>> action,
        CancellationToken ct,
        int maxRetries = DefaultMaxRetries,
        TimeSpan? initialDelay = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Action<int, Exception>? onRetry = null)
    {
        delay ??= Task.Delay;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await action(ct).ConfigureAwait(false);
            }
            catch (Exception e) when (attempt < maxRetries && IsTransient(e, ct))
            {
                onRetry?.Invoke(attempt + 1, e);
                await delay(DelayFor(attempt, initialDelay ?? DefaultInitialDelay), ct).ConfigureAwait(false);
            }
        }
    }
}
