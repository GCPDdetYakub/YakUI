using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YakUI.App.Resources;
using YakUI.Core.Archive;
using YakUI.Core.Compat;
using YakUI.Core.Versioning;

namespace YakUI.App.ViewModels;

/// <summary>0.4.19 (FR-32a): совместимость выбранной версии словами и проверка по файлу при открытии карточки.</summary>
public sealed partial class PackageCardViewModel
{
    private CancellationTokenSource? _fitCts;

    /// <summary>Версии, файл которых проверить не удалось: по метке они подходят.</summary>
    private readonly HashSet<string> _accepted = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Файл выбранной версии читается (только сборки плагина).</summary>
    [ObservableProperty]
    private bool _isCheckingFile;

    /// <summary>«Проверяю 8.2.1…» / «Проверено версий: 4 — подходящей нет».</summary>
    [ObservableProperty]
    private string? _olderText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckOlder))]
    private bool _isCheckingOlder;

    internal Task LastFileCheck { get; private set; } = Task.CompletedTask;

    /// <summary>Проверка по файлу дала новый итог — каталог обновляет плитку.</summary>
    public event Action? FileChecked;

    private CompatibilityStatus? FitStatus => SelectedVersion is { } v ? v.Status : Item?.Entry.Status;

    public bool FitNative => FitStatus == CompatibilityStatus.Native;

    public bool FitBackward => FitStatus == CompatibilityStatus.BackwardCompatible;

    public bool FitIncompatible => FitStatus == CompatibilityStatus.Incompatible;

    /// <summary>Причина под серой «Установить»; null — по метке и файлу ставить можно.</summary>
    public string? BlockedReason => _target is { } t && SelectedVersion is { } v ? CompatWords.Blocked(v.Status, v.StatusTag, v.Verdict, t) : null;

    /// <summary>«Собран под Rhino 8 — в Rhino 7 может не работать»: установка разрешена.</summary>
    public string? FitWarning => _target is { } t && SelectedVersion?.Verdict is { Fit: FileFit.NewerRhino } n
        ? string.Format(CultureInfo.CurrentCulture, Strings.Fit_WarnNewer, n.RhinoMajor, t.Major) : null;

    /// <summary>«Версия для цели»: нет подходящей — «нет».</summary>
    public string? TargetVersionText => Item is not { } i ? null
        : i.Entry.Status == CompatibilityStatus.Incompatible ? Strings.Fit_NoVersion : i.Version;

    private static bool IsOk(VersionRowViewModel v) =>
        v.Status is CompatibilityStatus.Native or CompatibilityStatus.BackwardCompatible or CompatibilityStatus.Unrestricted
        && v.Verdict?.Fit != FileFit.NewerRhino;

    /// <summary>Другая версия, которая подходит: проверена по файлу или с номером Rhino в метке; ищется, когда выбранная не ставится.</summary>
    private VersionRowViewModel? Suitable => BlockedReason is null ? null : Versions.FirstOrDefault(v => !ReferenceEquals(v, SelectedVersion)
        && !v.IsPrerelease && IsOk(v) && (v.Verdict is { Fit: FileFit.Fits } || _accepted.Contains(v.Version) || v.StatusTag?.RhinoMajor is not null));

    public string? SuitableText => Suitable is { } v && _target is { } t
        ? string.Format(CultureInfo.CurrentCulture, Strings.Fit_Suitable, t.Major, v.Version) : null;

    [RelayCommand]
    private void SelectSuitable()
    {
        if (Suitable is { } v)
            SelectedVersion = v;
    }

    private List<VersionRowViewModel> Unchecked => SelectedVersion is not { } s ? []
        : Versions.SkipWhile(v => !ReferenceEquals(v, s)).Skip(1)
            .Where(v => !v.IsPrerelease && IsOk(v) && v.Verdict is null && v.Best?.Url is not null && !_accepted.Contains(v.Version)).ToList();

    /// <summary>Выбранная не ставится, готовой замены нет, а ниже есть непроверенные версии.</summary>
    public bool CanCheckOlder => !IsCheckingOlder && BlockedReason is not null && Suitable is null && Unchecked.Count > 0;

    /// <summary>«8.2.2 — только для Rhino 8»: самая новая версия установленного пакета этой цели не подходит.</summary>
    public string? UpdateBlockedText
    {
        get
        {
            if (Item is not { Entry.InstalledVersion: { } installed } || _target is not { } t || !PackageVersion.TryParse(installed, out var current))
                return null;
            var newest = Versions.FirstOrDefault(v => !v.IsPrerelease);
            if (newest is not { Status: CompatibilityStatus.Incompatible } || !PackageVersion.TryParse(newest.Version, out var top) || top <= current)
                return null;
            var rhino = newest.Verdict is { Fit: FileFit.WrongRuntime, RhinoMajor: { } m } ? m.ToString(CultureInfo.InvariantCulture)
                : newest.StatusTag is not { RhinoMajor: { } major, Platform: not DistributionPlatform.Mac } tag ? null
                : major == t.Major ? string.Format(CultureInfo.CurrentCulture, Strings.Tag_From, CompatWords.Number(tag))
                : CompatWords.Number(tag);
            return rhino is null ? null : string.Format(CultureInfo.CurrentCulture, Strings.Fit_OnlyFor, newest.Version, rhino);
        }
    }

    /// <summary>«В Rhino 7 у вас уже есть anemone 0.4 — установлен вручную, это другая сборка».</summary>
    public string? SameNameText => Item is { } i && _target is { } t ? _source.SameNameNote(i.Name, t) : null;

    /// <summary>0.4.19 (FR-57f): «Grasshopper 2: отключено · Включить» у установленного пакета.</summary>
    public bool IsGh2Off => Item is { Entry.InstalledVersion: not null } i && _target is { } t && _source.Grasshopper2Of(i.Name, t) == Core.Install.Gh2State.Off;

    public bool CanEnableGh2 => IsGh2Off && _target is { } t && Core.Install.Gh2Part.IsSupported(t.Major);

    [RelayCommand]
    private async Task EnableGh2()
    {
        if (CanEnableGh2 && await _source.EnableGrasshopper2Async(Item!.Name, _target!.Value) is { } outcome)
            InstallMessage = outcome.Message;
    }

    /// <summary>Прочитать сборки выбранной версии; метка автора «не подходит» не смягчается — такой файл не читается.</summary>
    private void CheckFile()
    {
        _fitCts?.Cancel();
        IsCheckingOlder = false;
        OlderText = null;
        IsCheckingFile = false;
        LastFileCheck = Task.CompletedTask;
        if (SelectedVersion is not { Best: { Url: { } url } best } row || _target is not { } target || row.Verdict is not null
            || row.Status is CompatibilityStatus.Incompatible or CompatibilityStatus.Unknown or null)
            return;
        var cts = _fitCts = new CancellationTokenSource();
        IsCheckingFile = true;
        var inspection = LastInspection;
        LastFileCheck = Task.Run(async () =>
        {
            await inspection.ConfigureAwait(false); // тот же файл второй раз не читается
            var verdict = await _source.CheckFileAsync(url, best.Filename, best.Tag, target, cts.Token).ConfigureAwait(false);
            _ui.Post(() =>
            {
                if (cts.IsCancellationRequested)
                    return;
                IsCheckingFile = false;
                SetVerdict(row, verdict);
                UpdateAvailability();
                OnPropertyChanged(nameof(RuntimeText));
                if (verdict is { Fit: not FileFit.Fits })
                    FileChecked?.Invoke();
            });
        }, cts.Token);
    }

    private static void SetVerdict(VersionRowViewModel row, FileVerdict? verdict)
    {
        row.Verdict = verdict;
        foreach (var d in row.Distributions.Where(d => ReferenceEquals(d.Distribution, row.Best)))
            d.Verdict = verdict;
    }

    /// <summary>«Проверить более старые версии»: вниз по одной до первой подходящей.</summary>
    [RelayCommand]
    private async Task CheckOlder()
    {
        if (!CanCheckOlder || _target is not { } target)
            return;
        _fitCts?.Cancel();
        var cts = _fitCts = new CancellationTokenSource();
        IsCheckingOlder = true;
        var count = 0;
        try
        {
            foreach (var row in Unchecked)
            {
                OlderText = string.Format(CultureInfo.CurrentCulture, Strings.Fit_Checking, row.Version);
                var best = row.Best!;
                var verdict = await _source.CheckFileAsync(best.Url!, best.Filename, best.Tag, target, cts.Token);
                if (cts.IsCancellationRequested)
                    return;
                count++;
                SetVerdict(row, verdict);
                if (verdict is null)
                    _accepted.Add(row.Version);
                if (Suitable is not null)
                    break;
            }

            OlderText = Suitable is null ? string.Format(CultureInfo.CurrentCulture, Strings.Fit_NoneFound, count) : null;
        }
        catch (OperationCanceledException)
        {
            // выбрана другая версия или другой пакет
        }
        finally
        {
            if (ReferenceEquals(_fitCts, cts))
            {
                IsCheckingOlder = false;
                RefreshReasons();
                FileChecked?.Invoke();
            }
        }
    }

    /// <summary>Кнопка нажата раньше, чем прочитан файл: дождаться итога; false — ставить нельзя.</summary>
    private async Task<bool> FitConfirmedAsync()
    {
        if (IsCheckingFile)
        {
            InstallMessage = Strings.Fit_CheckingFile;
            try
            {
                await LastFileCheck;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            finally
            {
                InstallMessage = null;
            }
        }

        return BlockedReason is null;
    }

    private void RefreshFit()
    {
        foreach (var name in new[] { nameof(FitNative), nameof(FitBackward), nameof(FitIncompatible), nameof(BlockedReason), nameof(FitWarning), nameof(TargetVersionText),
                     nameof(SuitableText), nameof(CanCheckOlder), nameof(UpdateBlockedText), nameof(SameNameText), nameof(IsGh2Off), nameof(CanEnableGh2) })
            OnPropertyChanged(name);
    }
}
