using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YakUI.App.Resources;
using YakUI.Core.Install;

namespace YakUI.App.ViewModels;

/// <summary>Строка окна «Открыть список» (FR-106).</summary>
public sealed partial class ShareRowViewModel : ObservableObject
{
    public ShareRowViewModel(ShareEntry entry, string? file)
    {
        Entry = entry;
        File = file;
        // package — из каталога; local package и manual — только из архива (из .txt нужен файл).
        CanInstall = entry.Kind == ShareKind.Package || file is not null;
        _isChecked = CanInstall;
    }

    public ShareEntry Entry { get; }

    /// <summary>Файл или папка из архива: <c>.yak</c> (local package) или папка (manual); null — из .txt.</summary>
    public string? File { get; }

    public string Title => Entry.Version is { } v ? $"{Entry.Name} {v}" : Entry.Name;

    /// <summary>Термины FR-55c (только на английском) и место manual.</summary>
    public string KindText => Entry.Kind switch
    {
        ShareKind.Package => InstallPlaces.Package,
        ShareKind.LocalPackage => InstallPlaces.LocalPackage,
        _ => Entry.Place is { } p ? $"{InstallPlaces.Manual} · {p}" : InstallPlaces.Manual,
    };

    public bool CanInstall { get; }

    /// <summary>«нужен файл» — local package и manual из списка .txt.</summary>
    public bool NeedsFile => !CanInstall;

    [ObservableProperty]
    private bool _isChecked;
}

/// <summary>
/// Окно «Открыть список» (FR-106): строки с галочками, «Установить отмеченные». package — из каталога (версии на сервере
/// нет — самая новая); local package и manual из .txt — серые, «нужен файл», ссылка на Food4Rhino; из архива — по своему
/// типу: <c>.yak</c> → <c>packages</c> (FR-101c), manual — три режима FR-101b. Для всего полученного — FR-101b, FR-103, ОВ-20.
/// </summary>
public sealed partial class ShareOpenViewModel : ObservableObject
{
    private readonly Func<ShareEntry, Task<string>> _installPackage;
    private readonly Func<string, Task<string?>> _importFile;
    private readonly Action _openFood4Rhino;

    public ShareOpenViewModel(string source, int? rhinoMajor, IReadOnlyList<ShareRowViewModel> rows, Func<ShareEntry, Task<string>> installPackage,
        Func<string, Task<string?>> importFile, Action openFood4Rhino)
    {
        _installPackage = installPackage;
        _importFile = importFile;
        _openFood4Rhino = openFood4Rhino;
        Rows = new ObservableCollection<ShareRowViewModel>(rows);
        Title = string.Format(CultureInfo.CurrentCulture, Strings.Share_OpenTitle, Path.GetFileName(source),
            rhinoMajor?.ToString(CultureInfo.InvariantCulture) ?? "?");
        foreach (var r in Rows)
            r.PropertyChanged += (_, _) => InstallCommand.NotifyCanExecuteChanged();
    }

    public string Title { get; }

    public ObservableCollection<ShareRowViewModel> Rows { get; }

    public bool HasNeedsFile => Rows.Any(r => r.NeedsFile);

    public event Action? CloseRequested;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string? _message;

    private bool CanInstall() => !IsBusy && Rows.Any(r => r.IsChecked && r.CanInstall);

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task Install()
    {
        IsBusy = true;
        var lines = new List<string>();
        try
        {
            foreach (var r in Rows.Where(r => r.IsChecked && r.CanInstall).ToList())
            {
                if (r.Entry.Kind == ShareKind.Package && r.File is null)
                    lines.Add(await _installPackage(r.Entry));
                else if (r.File is { } file && await _importFile(file) is { } line)
                    lines.Add(line);
            }
        }
        finally
        {
            IsBusy = false;
        }

        Message = string.Join(Environment.NewLine, lines);
    }

    [RelayCommand]
    private void OpenFood4Rhino() => _openFood4Rhino();

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();
}
