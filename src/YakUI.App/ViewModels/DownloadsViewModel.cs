using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YakUI.App.Resources;
using YakUI.App.Services;
using YakUI.Core.Downloads;

namespace YakUI.App.ViewModels;

/// <summary>Данные экрана «Загрузки»: очередь, реестр, файловые действия.</summary>
public interface IDownloadsSource
{
    DownloadQueue Queue { get; }

    string Directory { get; }

    IReadOnlyList<DownloadRecord> Library();

    /// <summary>Дата публикации версии: из реестра, для старых записей — из каталога (FR-37b).</summary>
    DateTimeOffset? PublishedAt(DownloadRecord record);

    void Forget(DownloadRecord record);

    bool OpenFolder(string path);

    bool Reveal(string file);
}

/// <summary>Строка очереди (FR-38).</summary>
public sealed partial class DownloadItemViewModel : ObservableObject
{
    private readonly DownloadQueue _queue;

    private readonly Action<DownloadItemViewModel>? _removed;

    public DownloadItemViewModel(DownloadItem item, DownloadQueue queue, Action<DownloadItemViewModel>? removed = null)
    {
        Item = item;
        _queue = queue;
        _removed = removed;
        Update();
    }

    public DownloadItem Item { get; }

    public string Filename => Item.Request.Filename;

    public string? PackageText => Item.Request.Package is { } p ? $"{p} {Item.Request.Version}" : null;

    [ObservableProperty]
    private string _stateText = "";

    [ObservableProperty]
    private double _percent;

    [ObservableProperty]
    private bool _isIndeterminate;

    [ObservableProperty]
    private string _sizeText = "";

    [ObservableProperty]
    private string? _error;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _canCancel;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RetryCommand))]
    private bool _canRetry;

    [ObservableProperty]
    private bool _isFailed;

    /// <summary>FR-38: докачка невозможна — загрузка начата заново.</summary>
    [ObservableProperty]
    private string? _note;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    private bool _canRemove;

    internal void Update()
    {
        StateText = Item.State switch
        {
            DownloadState.Queued => Strings.Dl_State_Queued,
            DownloadState.Running => Strings.Dl_State_Running,
            DownloadState.Verifying => Strings.Dl_State_Verifying,
            DownloadState.Completed => Strings.Dl_State_Completed,
            DownloadState.AlreadyDownloaded => Strings.Dl_State_Already,
            DownloadState.Failed => Strings.Dl_State_Failed,
            _ => Strings.Dl_State_Cancelled,
        };
        IsIndeterminate = Item.State is DownloadState.Queued or DownloadState.Verifying || (Item.State == DownloadState.Running && Item.BytesTotal is null);
        Percent = Item.BytesTotal is > 0 ? 100.0 * Item.BytesDone / Item.BytesTotal.Value : Item.IsFinished ? 100 : 0;
        SizeText = Item.BytesTotal is { } total
            ? $"{DistributionRowViewModel.FormatSize(Item.BytesDone)} / {DistributionRowViewModel.FormatSize(total)}"
            : Item.BytesDone > 0 ? DistributionRowViewModel.FormatSize(Item.BytesDone) : "";
        Error = Item.Error;
        IsFailed = Item.State == DownloadState.Failed;
        CanCancel = !Item.IsFinished;
        CanRetry = Item.CanRetry;
        CanRemove = Item.CanRetry;
        Note = Item.Restarted ? Strings.Dl_Restarted : null;
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _queue.Cancel(Item);

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private void Retry() => _queue.Retry(Item);

    /// <summary>FR-38: убрать из очереди вместе с <c>.part</c>.</summary>
    [RelayCommand(CanExecute = nameof(CanRemove))]
    private void Remove()
    {
        _queue.Remove(Item);
        _removed?.Invoke(this);
    }
}

/// <summary>Файл библиотеки загрузок (FR-35, FR-37).</summary>
public sealed class LibraryRowViewModel
{
    public LibraryRowViewModel(DownloadRecord record, DateTimeOffset? publishedAt = null)
    {
        Record = record;
        Exists = record.FileExists;
        var published = record.PublishedAt ?? publishedAt;
        PublishedText = published is { } p ? p.ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.CurrentCulture) : "—";
    }

    /// <summary>FR-37b (v0.2.15): основная дата — публикация версии.</summary>
    public string PublishedText { get; }

    public DownloadRecord Record { get; }

    public string Filename => Record.Filename;

    public string PackageText => Record.Package is { } p ? $"{p} {Record.Version}" : "";

    public string? Tag => Record.Tag;

    public string Size => DistributionRowViewModel.FormatSize(Record.Size);

    /// <summary>Когда скачан.</summary>
    public string Date => string.Format(CultureInfo.CurrentCulture, Strings.Dl_Downloaded, Record.CompletedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.CurrentCulture));

    /// <summary>FR-37b: подсказка «дата файла на сервере» (Last-Modified); у файлов, скачанных до v7, — «—».</summary>
    public string ServerDate => Record.ServerModifiedAt is { } d
        ? string.Format(CultureInfo.CurrentCulture, Strings.Dl_ServerDate, d.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.CurrentCulture))
        : Strings.Dl_ServerDateUnknown;

    public string ShortSha => Record.Sha256.Length > 12 ? Record.Sha256[..12] + "…" : Record.Sha256;

    public bool Exists { get; }

    public string? MissingText => Exists ? null : Strings.Dl_Missing;
}

/// <summary>
/// Экран «Загрузки» (10, FR-35…FR-38): очередь с прогрессом, отменой и повтором; библиотека скачанных .yak
/// с SHA-256; «показать в папке» и «удалить файл» с подтверждением (FR-85). Очистка по N последних (FR-39) — позже.
/// </summary>
public sealed partial class DownloadsViewModel : ScreenViewModel
{
    private readonly IDownloadsSource _source;
    private readonly IUiDispatcher _ui;
    private readonly IDialogService _dialogs;
    private readonly Dictionary<DownloadItem, DownloadItemViewModel> _byItem = [];

    public DownloadsViewModel(IDownloadsSource source, IUiDispatcher ui, IDialogService dialogs)
        : base(ScreenKind.Downloads, Strings.Nav_Downloads)
    {
        _source = source;
        _ui = ui;
        _dialogs = dialogs;
        _folderText = string.Format(CultureInfo.CurrentCulture, Strings.Dl_Folder, source.Directory);
        _source.Queue.Changed += PostItemChanged;
        foreach (var item in _source.Queue.Items)
            OnItemChanged(item);
        RefreshLibrary();
    }

    private void PostItemChanged(YakUI.Core.Downloads.DownloadItem item) => _ui.Post(() => OnItemChanged(item));

    /// <summary>0.4.17: окно пересоздано — от общей очереди отписаться.</summary>
    public void Detach() => _source.Queue.Changed -= PostItemChanged;

    [ObservableProperty]
    private string _folderText;

    /// <summary>Папка загрузок изменена в «Настройках» (FR-35).</summary>
    public void Reload()
    {
        FolderText = string.Format(CultureInfo.CurrentCulture, Strings.Dl_Folder, _source.Directory);
        RefreshLibrary();
    }

    public ObservableCollection<DownloadItemViewModel> Queue { get; } = [];

    [ObservableProperty]
    private ObservableCollection<LibraryRowViewModel> _library = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RevealCommand), nameof(DeleteCommand))]
    private LibraryRowViewModel? _selectedFile;

    [ObservableProperty]
    private bool _isQueueEmpty = true;

    [ObservableProperty]
    private bool _isLibraryEmpty = true;

    private void OnItemChanged(DownloadItem item)
    {
        if (!_byItem.TryGetValue(item, out var vm))
        {
            vm = new DownloadItemViewModel(item, _source.Queue, r =>
            {
                Queue.Remove(r);
                _byItem.Remove(r.Item);
                IsQueueEmpty = Queue.Count == 0;
            });
            _byItem[item] = vm;
            Queue.Insert(0, vm);
        }

        vm.Update();
        IsQueueEmpty = Queue.Count == 0;
        if (item.State is DownloadState.Completed or DownloadState.AlreadyDownloaded)
            RefreshLibrary();
        UpdateStatusLine(item);
    }

    // ---- FR-38: ход загрузки в нижней строке слева ----

    private readonly List<DownloadItem> _batch = [];

    private static bool IsActive(DownloadItem i) => i.State is DownloadState.Queued or DownloadState.Running or DownloadState.Verifying;

    /// <summary>
    /// «ЗАГРУЗКА &lt;Имя&gt; &lt;версия&gt; · 45 % · 3,2 / 7,1 МБ»; несколько — «ЗАГРУЗКА 2 ИЗ 5 · 45 %»; ошибка — «ЗАГРУЗКА: ОШИБКА
    /// &lt;Имя&gt;» (цвет Error). null — ничего не качается: строка возвращается к прежнему тексту.
    /// </summary>
    [ObservableProperty]
    private string? _statusLine;

    [ObservableProperty]
    private bool _statusLineIsError;

    private void UpdateStatusLine(DownloadItem changed)
    {
        // Пачка — загрузки, начатые с того момента, когда очередь была пуста.
        if (IsActive(changed) && !_batch.Contains(changed))
        {
            if (!_batch.Any(IsActive))
                _batch.Clear();
            _batch.Add(changed);
        }

        var failed = _batch.LastOrDefault(i => i.State == DownloadState.Failed);
        if (failed is not null)
        {
            StatusLine = string.Format(CultureInfo.CurrentCulture, Strings.Dl_StatusError, NameOf(failed));
            StatusLineIsError = true;
            return;
        }

        StatusLineIsError = false;
        if (!_batch.Any(IsActive))
        {
            StatusLine = null;
            _batch.Clear();
            return;
        }

        StatusLine = Format(_batch);
    }

    /// <summary>Щелчок по строке открыл «Загрузки»: ошибка показана — строка возвращается к прежнему тексту.</summary>
    public void AcknowledgeStatus()
    {
        if (!StatusLineIsError)
            return;
        _batch.RemoveAll(i => !IsActive(i));
        StatusLineIsError = false;
        StatusLine = _batch.Count == 0 ? null : Format(_batch);
    }

    private static string NameOf(DownloadItem i) =>
        i.Request.Package is { } p ? (i.Request.Version is { } v ? $"{p} {v}" : p) : i.Request.Filename;

    /// <summary>Текст строки для пачки загрузок (общий процент — по байтам; неизвестный размер — без процента).</summary>
    internal static string Format(IReadOnlyList<DownloadItem> batch)
    {
        static bool Done(DownloadItem i) => i.State is DownloadState.Completed or DownloadState.AlreadyDownloaded or DownloadState.Cancelled;
        long done = 0, total = 0;
        var known = true;
        foreach (var i in batch)
        {
            var size = i.BytesTotal ?? i.Request.ExpectedSize;
            if (size is not { } t || t <= 0)
            {
                known &= Done(i);
                continue;
            }

            total += t;
            done += Done(i) ? t : Math.Min(i.BytesDone, t);
        }

        var percent = known && total > 0 ? (int)(done * 100 / total) : (int?)null;
        string Pct() => percent is { } p ? " · " + string.Format(CultureInfo.CurrentCulture, "{0} %", p) : "";
        if (batch.Count == 1)
        {
            var i = batch[0];
            var size = i.BytesTotal ?? i.Request.ExpectedSize;
            var mb = size is { } s && s > 0
                ? " · " + string.Format(CultureInfo.CurrentCulture, Strings.Dl_StatusMb, i.BytesDone / 1048576.0, s / 1048576.0)
                : "";
            return string.Format(CultureInfo.CurrentCulture, Strings.Dl_StatusOne, NameOf(i)) + Pct() + mb;
        }

        var current = Math.Min(batch.Count, batch.Count(Done) + batch.Count(i => i.State == DownloadState.Failed) + 1);
        return string.Format(CultureInfo.CurrentCulture, Strings.Dl_StatusMany, current, batch.Count) + Pct();
    }

    [RelayCommand]
    public void RefreshLibrary()
    {
        var selected = SelectedFile?.Record.Id;
        Library = new ObservableCollection<LibraryRowViewModel>(_source.Library().Select(r => new LibraryRowViewModel(r, _source.PublishedAt(r))));
        SelectedFile = Library.FirstOrDefault(r => r.Record.Id == selected);
        IsLibraryEmpty = Library.Count == 0;
    }

    [RelayCommand]
    private void ClearFinished()
    {
        _source.Queue.ClearFinished();
        foreach (var vm in Queue.Where(q => q.Item.IsFinished).ToList())
        {
            Queue.Remove(vm);
            _byItem.Remove(vm.Item);
        }

        IsQueueEmpty = Queue.Count == 0;
    }

    [RelayCommand]
    private void OpenFolder() => _source.OpenFolder(_source.Directory);

    private bool HasFile() => SelectedFile is not null;

    [RelayCommand(CanExecute = nameof(HasFile))]
    private void Reveal()
    {
        if (SelectedFile is { } f)
            _source.Reveal(f.Record.Path);
    }

    /// <summary>Удалить файл из библиотеки — только после подтверждения (FR-85). Удаляется только сам файл в папке загрузок.</summary>
    [RelayCommand(CanExecute = nameof(HasFile))]
    private async Task DeleteAsync()
    {
        if (SelectedFile is not { } f)
            return;
        var ok = await _dialogs.ConfirmAsync(Strings.Dl_DeleteTitle, string.Format(CultureInfo.CurrentCulture, Strings.Dl_DeleteConfirm, f.Filename), Strings.Dl_Delete);
        if (!ok)
            return;
        _source.Forget(f.Record);
        RefreshLibrary();
    }
}
