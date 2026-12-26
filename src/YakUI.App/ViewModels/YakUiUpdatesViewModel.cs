using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YakUI.App.Resources;
using YakUI.App.Services;
using YakUI.Core.Logging;
using YakUI.Core.Settings;
using YakUI.Core.Tools;
using YakUI.Core.Versioning;

namespace YakUI.App.ViewModels;

/// <summary>
/// Проверка новой версии YakUI (NFR-01a): при запуске не чаще раза в сутки и кнопкой «Проверить обновления»; новее —
/// «Доступна YakUI X ↗» внизу окна и в «О программе» (с датой). Без сети — молча, запись в лог. Галочка «Проверять
/// обновления YakUI» — в «Настройках». Скачивание и запуск установщика — NFR-01b (1.1).
/// </summary>
public sealed partial class YakUiUpdatesViewModel : ObservableObject
{
    private readonly Func<CancellationToken, Task<YakUiRelease?>> _check;
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly Func<string, bool> _openUrl;
    private readonly IUiDispatcher _ui;
    private readonly IAppLog? _log;
    private readonly TimeProvider _time;
    private readonly string _current;

    public YakUiUpdatesViewModel(Func<CancellationToken, Task<YakUiRelease?>> check, AppSettings settings, Action save, Func<string, bool> openUrl,
        IUiDispatcher ui, IAppLog? log = null, TimeProvider? time = null, string? currentVersion = null)
    {
        _check = check;
        _settings = settings;
        _save = save;
        _openUrl = openUrl;
        _ui = ui;
        _log = log;
        _time = time ?? TimeProvider.System;
        _current = currentVersion ?? YakUI.Core.AppInfo.Version;
        // Найденная ранее версия — пока она новее установленной (после обновления YakUI пропадает).
        _available = IsNewer(settings.AvailableYakUi) ? settings.AvailableYakUi : null;
    }

    /// <summary>Найденный выпуск новее установленного; null — нет.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate), nameof(FooterText), nameof(AboutText))]
    [NotifyCanExecuteChangedFor(nameof(OpenReleaseCommand))]
    private YakUiRelease? _available;

    public bool HasUpdate => Available is not null;

    /// <summary>Нижняя строка окна: «Доступна YakUI 0.5.0 ↗».</summary>
    public string? FooterText => Available is { } r ? string.Format(CultureInfo.CurrentCulture, Strings.Upd_Footer, r.Version) : null;

    /// <summary>«О программе»: то же с датой выпуска, или итог ручной проверки.</summary>
    public string? AboutText => Available is { } r
        ? string.Format(CultureInfo.CurrentCulture, Strings.Upd_About, r.Version, r.PublishedAt?.ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.CurrentCulture) ?? "—")
        : Status;

    /// <summary>Итог ручной проверки: «установлена последняя версия» или ошибка.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AboutText))]
    private string? _status;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckNowCommand))]
    private bool _isChecking;

    /// <summary>Галочка «Проверять обновления YakUI» (по умолчанию включена).</summary>
    public bool CheckEnabled
    {
        get => _settings.CheckYakUiUpdates;
        set
        {
            if (_settings.CheckYakUiUpdates == value)
                return;
            _settings.CheckYakUiUpdates = value;
            _save();
            OnPropertyChanged();
        }
    }

    /// <summary>Проверка при запуске: включена и прошло не меньше суток с прошлой.</summary>
    public Task StartupCheckAsync()
    {
        if (!_settings.CheckYakUiUpdates)
            return Task.CompletedTask;
        if (_settings.LastYakUiCheck is { } last && _time.GetUtcNow() - last < TimeSpan.FromDays(1))
            return Task.CompletedTask;
        return CheckAsync(manual: false);
    }

    private bool CanCheck() => !IsChecking;

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private Task CheckNow() => CheckAsync(manual: true);

    private bool CanOpen() => Available is not null;

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private void OpenRelease()
    {
        if (Available is { } r)
            _openUrl(r.Page);
    }

    internal async Task CheckAsync(bool manual)
    {
        _ui.Post(() => IsChecking = true);
        try
        {
            var found = await _check(CancellationToken.None).ConfigureAwait(false);
            _settings.LastYakUiCheck = _time.GetUtcNow();
            _settings.AvailableYakUi = found;
            _save();
            _log?.Info(found is null ? "Проверка обновлений YakUI: новее нет." : $"Проверка обновлений YakUI: доступна {found.Version} ({found.Page}).");
            _ui.Post(() =>
            {
                Available = found;
                Status = manual && found is null ? string.Format(CultureInfo.CurrentCulture, Strings.Upd_UpToDate, _current) : null;
            });
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Без сети — молча (NFR-01a), только запись в лог; при ручной проверке — короткое сообщение.
            _log?.Info($"Проверка обновлений YakUI не выполнена: {e.Message}");
            if (manual)
                _ui.Post(() => Status = Strings.Upd_Failed);
        }
        finally
        {
            _ui.Post(() => IsChecking = false);
        }
    }

    private bool IsNewer(YakUiRelease? r) =>
        r is not null && PackageVersion.TryParse(r.Version, out var v) && PackageVersion.TryParse(_current, out var c) && v.CompareTo(c) > 0;
}
