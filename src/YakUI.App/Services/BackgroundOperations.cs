using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YakUI.App.Resources;
using YakUI.Core.Logging;

namespace YakUI.App.Services;

public enum OperationState
{
    Running,
    Succeeded,
    Failed,
    Cancelled,
}

/// <summary>Контекст фоновой операции: отмена и отчёт о прогрессе (FR-84).</summary>
public sealed class OperationContext
{
    private readonly BackgroundOperation _op;

    internal OperationContext(BackgroundOperation op, CancellationToken token)
    {
        _op = op;
        Token = token;
    }

    public CancellationToken Token { get; }

    /// <summary>Прогресс 0…1; null — неопределённый.</summary>
    public void Report(double? fraction, string? detail = null) => _op.Update(fraction, detail is null ? null : () => detail);

    /// <summary>Подробность вычисляется в UI-потоке — на текущем языке (0.4.17: язык меняется, операция продолжается).</summary>
    public void Report(double? fraction, Func<string> detail) => _op.Update(fraction, detail);
}

/// <summary>Одна фоновая операция в строке состояния.</summary>
public sealed partial class BackgroundOperation : ObservableObject
{
    private readonly CancellationTokenSource _cts = new();
    private readonly IUiDispatcher _ui;
    private readonly Action<BackgroundOperation> _remove;

    private readonly Func<string> _title;

    internal BackgroundOperation(Func<string> title, bool cancellable, IUiDispatcher ui, Action<BackgroundOperation> remove)
    {
        _title = title;
        CanCancel = cancellable;
        _ui = ui;
        _remove = remove;
    }

    public string Title => _title();

    /// <summary>Язык сменён: название — на новом языке.</summary>
    internal void RefreshTitle() => OnPropertyChanged(nameof(Title));

    /// <summary>Выход из YakUI: отменить (без проверки <see cref="CanCancel"/> — её делает вызывающий).</summary>
    internal void Stop() => _cts.Cancel();

    public bool CanCancel { get; }

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private bool _isIndeterminate = true;

    [ObservableProperty]
    private string? _detail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(IsFinishedWithMessage))]
    private OperationState _state = OperationState.Running;

    public bool IsRunning => State == OperationState.Running;

    /// <summary>0.4.14: пока идёт, язык не переключается.</summary>
    public bool BlocksLanguage { get; init; } = true;

    public bool IsFinishedWithMessage => State is OperationState.Failed or OperationState.Cancelled;

    internal CancellationToken Token => _cts.Token;

    internal void Update(double? fraction, Func<string>? detail) => _ui.Post(() =>
    {
        IsIndeterminate = fraction is null;
        Progress = Math.Clamp(fraction ?? 0, 0, 1) * 100;
        if (detail is not null)
            Detail = detail();
    });

    internal void Finish(OperationState state, string? detail) => _ui.Post(() =>
    {
        State = state;
        if (detail is not null)
            Detail = detail;
        if (state == OperationState.Succeeded)
            _remove(this);
    });

    [RelayCommand]
    private void Cancel()
    {
        if (CanCancel && IsRunning)
            _cts.Cancel();
    }

    [RelayCommand]
    private void Dismiss() => _remove(this);
}

/// <summary>
/// Запуск долгих операций в фоне с отменой и прогрессом; UI не блокируется (FR-84).
/// Успешные операции исчезают из строки состояния, ошибки и отмены остаются до «Скрыть». Всё пишется в текстовый лог.
/// </summary>
public sealed class BackgroundOperations
{
    private readonly IUiDispatcher _ui;
    private readonly IAppLog _log;

    public BackgroundOperations(IUiDispatcher ui, IAppLog log)
    {
        _ui = ui;
        _log = log;
    }

    public ObservableCollection<BackgroundOperation> Items { get; } = [];

    private int _running;

    /// <summary>Число выполняющихся операций (FR-19: переключение yak — когда других нет).</summary>
    public int RunningCount => Volatile.Read(ref _running);

    /// <param name="blocksLanguage">
    /// 0.4.14: смену языка блокируют только изменения на диске (установка, удаление, обновление, перенос);
    /// построение каталога, проверка yak и тихие пересчёты — нет.
    /// </param>
    public Task RunAsync(string title, Func<OperationContext, Task> work, bool cancellable = true, bool blocksLanguage = true) =>
        RunAsync(() => title, work, cancellable, blocksLanguage);

    private readonly Dictionary<BackgroundOperation, Task> _tasks = [];
    private bool _stopping;

    /// <summary>YakUI закрывается: новые операции не начинаются.</summary>
    public bool IsStopping
    {
        get
        {
            lock (_tasks)
                return _stopping;
        }
    }

    /// <summary>
    /// Выход (0.4.17): отменить всё, что можно отменить, и дождаться конца; установка и удаление не прерываются —
    /// им даётся <paramref name="diskTimeout"/>. false — что-то не закончилось: базу закрывать нельзя.
    /// </summary>
    public async Task<bool> StopAsync(TimeSpan timeout, TimeSpan diskTimeout)
    {
        KeyValuePair<BackgroundOperation, Task>[] running;
        lock (_tasks)
        {
            _stopping = true;
            running = [.. _tasks];
        }

        foreach (var (op, _) in running.Where(r => r.Key.CanCancel))
            op.Stop();
        var all = Task.WhenAll(running.Select(r => r.Value));
        var limit = running.Any(r => !r.Key.CanCancel) ? diskTimeout : timeout;
        return await Task.WhenAny(all, Task.Delay(limit)).ConfigureAwait(false) == all;
    }

    /// <summary>Что ещё идёт (для лога при выходе).</summary>
    internal IReadOnlyList<string> Unfinished()
    {
        lock (_tasks)
            return [.. _tasks.Keys.Select(o => o.Title)];
    }

    /// <summary>Названия идущих операций — на новом языке.</summary>
    public void RefreshTitles()
    {
        foreach (var o in Items)
            o.RefreshTitle();
    }

    /// <param name="titleSource">Название: вычисляется заново после смены языка.</param>
    public Task RunAsync(Func<string> titleSource, Func<OperationContext, Task> work, bool cancellable = true, bool blocksLanguage = true)
    {
        var title = titleSource();
        var op = new BackgroundOperation(titleSource, cancellable, _ui, o => _ui.Post(() => Items.Remove(o))) { BlocksLanguage = blocksLanguage };
        lock (_tasks)
        {
            if (_stopping)
                return Task.CompletedTask;
            var task = Start(op, title, work);
            if (!task.IsCompleted)
            {
                _tasks[op] = task;
                _ = task.ContinueWith(_ =>
                {
                    lock (_tasks)
                        _tasks.Remove(op);
                }, TaskScheduler.Default);
            }

            return task;
        }
    }

    private Task Start(BackgroundOperation op, string title, Func<OperationContext, Task> work)
    {
        _ui.Post(() => Items.Add(op));
        _log.Info($"Операция начата: {title}");

        Interlocked.Increment(ref _running);
        return Task.Run(async () =>
        {
            try
            {
                await work(new OperationContext(op, op.Token)).ConfigureAwait(false);
                op.Finish(OperationState.Succeeded, null);
                _log.Info($"Операция завершена: {title}");
            }
            catch (OperationCanceledException) when (op.Token.IsCancellationRequested)
            {
                op.Finish(OperationState.Cancelled, Strings.Status_Cancelled);
                _log.Info($"Операция отменена: {title}");
            }
            catch (Exception e)
            {
                op.Finish(OperationState.Failed, string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Status_Failed, e.Message));
                _log.Error($"Операция завершилась ошибкой: {title}", e);
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        });
    }
}
