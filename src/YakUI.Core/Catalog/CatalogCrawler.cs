using System.Collections.Concurrent;
using System.Diagnostics;
using YakUI.Core.Api;
using YakUI.Core.Logging;

namespace YakUI.Core.Catalog;

/// <summary>Состояние обхода для индикатора в заголовке окна (FR-21).</summary>
public sealed record CrawlProgress(int Done, int Total, int Failed, int Concurrency, bool Throttled);

public sealed record CrawlResult(
    int IndexPackages,
    int Pending,
    int Fetched,
    int Failed,
    int ThrottleEvents,
    TimeSpan Duration,
    IReadOnlyList<string> FailedNames,
    bool IndexOffline = false);

public sealed record CrawlerOptions
{
    /// <summary>Максимум одновременных запросов (FR-20).</summary>
    public int MaxConcurrency { get; init; } = 6;

    /// <summary>Сколько успешных ответов подряд нужно, чтобы снова добавить один поток после замедления.</summary>
    public int SuccessesToSpeedUp { get; init; } = 25;

    /// <summary>Первая пауза при 429/503 без <c>Retry-After</c>; далее удваивается.</summary>
    public TimeSpan ThrottleBackoff { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan MaxThrottleBackoff { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Попыток на пакет при 429/503.</summary>
    public int MaxThrottledAttempts { get; init; } = 6;

    /// <summary>Попыток на пакет при сетевых ошибках и 5xx (кроме 503).</summary>
    public int MaxErrorAttempts { get; init; } = 2;

    /// <summary>
    /// Предел на одну попытку пакета (сверх таймаута клиента): ни один пакет не держит построение бесконечно.
    /// </summary>
    public TimeSpan PackageDeadline { get; init; } = TimeSpan.FromMinutes(3);
}

/// <summary>
/// Фоновый обход <c>/versions/{name}</c> для всех пакетов индекса (FR-20, FR-21).
/// Обходятся только пакеты без кэша или с изменившимся <c>updated_at</c> — поэтому после перезапуска обход
/// продолжается с места остановки. Лимиты API неизвестны (ОВ-07): при 429/503 число потоков уменьшается вдвое
/// и все потоки ждут паузу (<c>Retry-After</c> или экспоненциальную), затем темп восстанавливается по одному потоку.
/// Пакеты, видимые в интерфейсе, можно поднять в начало очереди (<see cref="Prioritize"/>).
/// </summary>
public sealed class CatalogCrawler
{
    private readonly CatalogService _catalog;
    private readonly CrawlerOptions _options;
    private readonly IAppLog? _log;
    private readonly TimeProvider _time;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    private readonly ConcurrentQueue<string> _priority = new();
    private readonly object _lock = new();

    private int _concurrency;
    private int _inFlight;
    private int _successStreak;
    private int _consecutiveThrottles;
    private DateTimeOffset _pauseUntil;

    public CatalogCrawler(CatalogService catalog, CrawlerOptions? options = null, IAppLog? log = null, TimeProvider? time = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _catalog = catalog;
        _options = options ?? new CrawlerOptions();
        _log = log;
        _time = time ?? TimeProvider.System;
        _delay = delay ?? Task.Delay;
        _concurrency = Math.Max(1, _options.MaxConcurrency);
    }

    /// <summary>Текущее допустимое число параллельных запросов (уменьшается при 429/503).</summary>
    public int CurrentConcurrency
    {
        get
        {
            lock (_lock)
                return _concurrency;
        }
    }

    /// <summary>Поднять пакеты в начало очереди (например, видимые строки каталога).</summary>
    public void Prioritize(IEnumerable<string> names)
    {
        foreach (var n in names)
            _priority.Enqueue(n);
    }

    /// <param name="forceIndex">Перечитать индекс с сервера, не глядя на срок свежести кэша (FR-21a).</param>
    public async Task<CrawlResult> RunAsync(IProgress<CrawlProgress>? progress = null, CancellationToken ct = default, bool forceIndex = false)
    {
        var sw = Stopwatch.StartNew();
        var index = await _catalog.GetIndexAsync(forceIndex, ct).ConfigureAwait(false);
        var indexTime = sw.Elapsed;
        _catalog.RemoveVersionsMissingFromIndex();

        _catalog.ClearFailures(); // «не удалось уточнить» перепроверяются при каждом обновлении каталога
        var pending = _catalog.GetPendingPackages();
        var byName = pending.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var queue = new ConcurrentQueue<PackageSummary>(pending);
        var done = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var busy = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase); // пакет в работе — второй поток его не берёт
        var failed = new ConcurrentBag<string>();
        var attempts = new ConcurrentDictionary<string, (int Throttled, int Errors)>(StringComparer.OrdinalIgnoreCase);
        var throttleEvents = 0;
        var fetched = 0;
        var total = pending.Count;

        _log?.Info($"Краулер: в индексе {index.Value.Count} пакетов (индекс {indexTime.TotalMilliseconds:0} мс), к загрузке {total}{(index.IsOffline ? " (сервер недоступен — работа по кэшу)" : "")}.");
        Report();

        if (index.IsOffline || total == 0)
            return new CrawlResult(index.Value.Count, total, 0, 0, 0, sw.Elapsed, [], index.IsOffline);

        var workers = Enumerable.Range(0, Math.Max(1, _options.MaxConcurrency)).Select(_ => WorkerAsync()).ToArray();
        await Task.WhenAll(workers).ConfigureAwait(false);

        sw.Stop();
        var result = new CrawlResult(index.Value.Count, total, fetched, failed.Count, throttleEvents, sw.Elapsed, failed.Order().ToList());
        var snap = Stopwatch.StartNew();
        var snapshot = _catalog.LoadSnapshot();
        _log?.Info($"Краулер: загружено {result.Fetched} из {total}, ошибок {result.Failed}{(result.Failed > 0 ? $" ({string.Join(", ", result.FailedNames)})" : "")}, замедлений {result.ThrottleEvents}, время {result.Duration:mm\\:ss} (индекс {indexTime.TotalMilliseconds:0} мс, версии {(result.Duration - indexTime).TotalSeconds:0.0} с); чтение каталога из базы {snap.ElapsedMilliseconds} мс, пакетов {snapshot.Packages.Count}.");
        return result;

        // Поток выходит, когда очередь пуста. Пакет, возвращённый в очередь после 429/503, заберёт тот же поток,
        // который его вернул: он продолжает цикл, поэтому ничего не теряется и никто не ждёт вечно.
        async Task WorkerAsync()
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                await AcquireAsync(ct).ConfigureAwait(false);

                if (!TryTake(out var package))
                {
                    Release();
                    return;
                }

                var requeue = false;
                var started = Stopwatch.StartNew();
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(_options.PackageDeadline);
                try
                {
                    await _catalog.FetchAndStoreAsync(package, deadline.Token).ConfigureAwait(false);
                    done[package.Name] = true;
                    Interlocked.Increment(ref fetched);
                    OnSuccess();
                    if (started.Elapsed > TimeSpan.FromSeconds(10))
                        _log?.Info($"Краулер: версии «{package.Name}» загружались {started.Elapsed.TotalSeconds:0} с.");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (YakApiException e) when (e.IsThrottling && !(e.StatusCode is not System.Net.HttpStatusCode.TooManyRequests && started.Elapsed > SlowGateway))
                {
                    Interlocked.Increment(ref throttleEvents);
                    OnThrottled(e.RetryAfter);
                    var a = attempts.AddOrUpdate(package.Name, (1, 0), (_, x) => (x.Throttled + 1, x.Errors));
                    if (a.Throttled < _options.MaxThrottledAttempts)
                        requeue = true;
                    else
                        Fail(package.Name, e);
                }
                catch (YakApiException e)
                {
                    var a = attempts.AddOrUpdate(package.Name, (0, 1), (_, x) => (x.Throttled, x.Errors + 1));
                    if (a.Errors < _options.MaxErrorAttempts && e.StatusCode is not System.Net.HttpStatusCode.NotFound)
                        requeue = true;
                    else
                        Fail(package.Name, e);
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    // Предел пакета, ошибка разбора, базы и любое другое исключение: поток не падает, пакет не висит.
                    var a = attempts.AddOrUpdate(package.Name, (0, 1), (_, x) => (x.Throttled, x.Errors + 1));
                    var reason = e is OperationCanceledException
                        ? new TimeoutException($"versions/{package.Name}: нет ответа за {_options.PackageDeadline.TotalSeconds:0} с.", e)
                        : e;
                    if (a.Errors < _options.MaxErrorAttempts)
                        requeue = true;
                    else
                        Fail(package.Name, reason);
                }
                finally
                {
                    busy.TryRemove(package.Name, out _);
                    if (requeue)
                        queue.Enqueue(package); // после снятия «в работе» — иначе другой поток его отбросит
                    Release();
                    Report();
                }
            }
        }

        bool TryTake(out PackageSummary package)
        {
            while (_priority.TryDequeue(out var name))
            {
                if (byName.TryGetValue(name, out var p) && !done.ContainsKey(name) && !failed.Contains(name) && busy.TryAdd(name, true))
                {
                    // Пакет может ещё лежать в обычной очереди — повтор отсеется проверкой done.
                    package = p;
                    return true;
                }
            }

            while (queue.TryDequeue(out var p))
            {
                if (!done.ContainsKey(p.Name) && busy.TryAdd(p.Name, true))
                {
                    package = p;
                    return true;
                }

                // В работе у другого потока (повтор из приоритетной очереди) — отбросить: тот поток сам вернёт его на повтор.
            }

            package = null!;
            return false;
        }

        void Fail(string name, Exception e)
        {
            if (done.ContainsKey(name))
                return;
            failed.Add(name);
            done[name] = true;
            _catalog.RecordFailure(name, e.Message);
            _log?.Warning($"Краулер: версии «{name}» не загружены: {e.Message}");
        }

        void Report() => progress?.Report(new CrawlProgress(
            done.Count, total, failed.Count, CurrentConcurrency, _time.GetUtcNow() < _pauseUntil));
    }

    /// <summary>
    /// 503/504 после долгого ожидания — сервер не успел собрать ответ для этого пакета (Keystone), а не просьба снизить
    /// темп: ошибка пакета (повтор по <see cref="CrawlerOptions.MaxErrorAttempts"/>), общая пауза не нужна.
    /// </summary>
    internal static readonly TimeSpan SlowGateway = TimeSpan.FromSeconds(20);

    /// <summary>Разрешение на запрос: ждёт конца общей паузы и места в текущем лимите запросов «в полёте».</summary>
    private async Task AcquireAsync(CancellationToken ct)
    {
        while (true)
        {
            TimeSpan wait;
            lock (_lock)
            {
                var pause = _pauseUntil - _time.GetUtcNow();
                if (pause > TimeSpan.Zero)
                {
                    wait = pause;
                }
                else if (_inFlight < _concurrency)
                {
                    _inFlight++;
                    return;
                }
                else
                {
                    wait = TimeSpan.FromMilliseconds(50);
                }
            }

            await _delay(wait, ct).ConfigureAwait(false);
        }
    }

    private void Release()
    {
        lock (_lock)
            _inFlight--;
    }

    private void OnSuccess()
    {
        lock (_lock)
        {
            _consecutiveThrottles = 0;
            if (_concurrency >= _options.MaxConcurrency)
                return;
            if (++_successStreak >= _options.SuccessesToSpeedUp)
            {
                _concurrency++;
                _successStreak = 0;
                _log?.Info($"Краулер: темп восстанавливается, потоков {_concurrency}.");
            }
        }
    }

    private void OnThrottled(TimeSpan? retryAfter)
    {
        lock (_lock)
        {
            _successStreak = 0;
            _consecutiveThrottles++;
            _concurrency = Math.Max(1, _concurrency / 2);

            var backoff = retryAfter ?? TimeSpan.FromTicks(Math.Min(
                _options.MaxThrottleBackoff.Ticks,
                _options.ThrottleBackoff.Ticks << Math.Min(_consecutiveThrottles - 1, 10)));
            var until = _time.GetUtcNow() + backoff;
            if (until > _pauseUntil)
                _pauseUntil = until;

            _log?.Warning($"Краулер: сервер просит снизить нагрузку (429/503); потоков {_concurrency}, пауза {backoff.TotalSeconds:0.#} с.");
        }
    }
}
