using System.Collections.Concurrent;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YakUI.App.Resources;
using YakUI.App.Services;
using YakUI.Core.Install;
using YakUI.Core.Logging;

namespace YakUI.App.ViewModels;

/// <summary>
/// Ход операции над пакетом для строки каталога, «Установленных» и карточки (FR-84a): полоса фоном строки,
/// подпись этапа, «Отмена» во время скачивания; при ошибке — подсветка и текст в подсказке.
/// Объект один на пакет: строки, созданные позже, видят тот же ход.
/// </summary>
public sealed partial class PackageProgress : ObservableObject
{
    private CancellationTokenSource? _download;

    /// <summary>Идёт операция (полоса видна).</summary>
    [ObservableProperty]
    private bool _isActive;

    /// <summary>0…100: доля скачанного; после скачивания — 100.</summary>
    [ObservableProperty]
    private double _percent;

    [ObservableProperty]
    private string? _stageText;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _canCancel;

    [ObservableProperty]
    private bool _isFailed;

    [ObservableProperty]
    private string? _errorText;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        try
        {
            _download?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // операция уже закончилась
        }
    }

    internal void Start(CancellationTokenSource download)
    {
        _download = download;
        IsFailed = false;
        ErrorText = null;
        Percent = 0;
        StageText = Strings.Prog_Downloading;
        CanCancel = true;
        IsActive = true;
    }

    internal void Downloading(double? fraction)
    {
        Percent = fraction is { } f ? Math.Clamp(f * 100, 0, 100) : Percent;
        StageText = fraction is { } p ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Prog_DownloadingPercent, (int)(p * 100)) : Strings.Prog_Downloading;
    }

    internal void Stage(string text)
    {
        CanCancel = false;
        Percent = 100;
        StageText = text;
    }

    internal void Finish(string? error)
    {
        CanCancel = false;
        IsActive = false;
        StageText = null;
        IsFailed = !string.IsNullOrEmpty(error);
        ErrorText = IsFailed ? error : null;
        _download = null;
    }
}

/// <summary>Реализация <see cref="IInstallProgress"/> для окна: обновления — в потоке интерфейса.</summary>
public sealed class InstallProgressTracker : IInstallProgress
{
    private readonly ConcurrentDictionary<string, PackageProgress> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly IUiDispatcher _ui;
    private readonly OperationJournal? _journal;

    public InstallProgressTracker(IUiDispatcher ui, OperationJournal? journal = null)
    {
        _ui = ui;
        _journal = journal;
    }

    /// <summary>Ход пакета (создаётся при первом обращении, затем тот же объект).</summary>
    public PackageProgress For(string package) => _items.GetOrAdd(package, _ => new PackageProgress());

    public IInstallProgressScope Begin(string package, CancellationToken ct)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var progress = For(package);
        _ui.Post(() => progress.Start(cts));
        return new Scope(this, package, progress, cts);
    }

    private sealed class Scope(InstallProgressTracker owner, string package, PackageProgress progress, CancellationTokenSource cts) : IInstallProgressScope
    {
        private long _lastPercent = -1;
        private bool _finished;

        public CancellationToken DownloadToken => cts.Token;

        public void Downloading(long done, long? total)
        {
            double? fraction = total is > 0 ? (double)done / total.Value : null;
            var percent = fraction is { } f ? (long)(f * 100) : -2;
            if (Interlocked.Exchange(ref _lastPercent, percent) == percent)
                return; // не чаще раза на процент
            owner._ui.Post(() => progress.Downloading(fraction));
        }

        public void Verifying() => owner._ui.Post(() => progress.Stage(Strings.Prog_Verifying));

        public void Installing() => owner._ui.Post(() => progress.Stage(Strings.Prog_Installing));

        public void Succeeded()
        {
            _finished = true;
            owner._ui.Post(() => progress.Finish(null));
        }

        public void Failed(string message)
        {
            _finished = true;
            var text = string.IsNullOrEmpty(message) ? null : message; // отмена — без подсветки
            if (text is not null)
                owner._journal?.Write("install", package, "error", details: new { error = text });
            owner._ui.Post(() => progress.Finish(text));
        }

        public void Dispose()
        {
            if (!_finished)
                owner._ui.Post(() => progress.Finish(null));
            cts.Dispose();
        }
    }
}
