using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YakUI.App.Resources;
using YakUI.App.Services;

namespace YakUI.App.ViewModels;

/// <summary>Главное окно: выпадающий список Rhino, навигация по экранам, строка фоновых операций (FR-80, FR-81, FR-84).</summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    /// <summary>Новая версия YakUI (NFR-01a): «Доступна YakUI X ↗» в нижней строке; null — в тестах без проверки.</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private YakUiUpdatesViewModel? _updates;

    public MainWindowViewModel(TargetSelectorViewModel target, BackgroundOperations operations, CatalogStatusViewModel catalogStatus, CatalogViewModel catalog, InstalledViewModel? installed = null, DownloadsViewModel? downloads = null,
        JournalViewModel? journal = null, SettingsViewModel? settings = null, HostsViewModel? hosts = null)
    {
        Target = target;
        Operations = operations;
        Settings = settings;
        // 0.4.14: и при завершении операции (строка с ошибкой остаётся в списке — CollectionChanged нет).
        operations.Items.CollectionChanged += OnOperationsChanged;
        foreach (var o in operations.Items)
            o.PropertyChanged += OnOperationChanged; // 0.4.17: операции переживают смену языка
        CatalogStatus = catalogStatus;
        Catalog = catalog;
        catalog.RefreshCatalog = catalogStatus.RefreshCommand; // FR-110h (11)
        Hosts = hosts;

        Screens =
        [
            // FR-80a: «Источники» и «Наборы» (этап 5) в 1.0 не показываются.
            catalog,
            (ScreenViewModel?)installed ?? new PlaceholderScreenViewModel(ScreenKind.Installed, Strings.Nav_Installed, PlaceholderScreenViewModel.Step("2.7"), target),
            (ScreenViewModel?)downloads ?? new PlaceholderScreenViewModel(ScreenKind.Downloads, Strings.Nav_Downloads, PlaceholderScreenViewModel.Step("2.8")),
            (ScreenViewModel?)journal ?? new PlaceholderScreenViewModel(ScreenKind.Journal, Strings.Nav_Journal, PlaceholderScreenViewModel.Step("2.11")),
            (ScreenViewModel?)settings ?? new PlaceholderScreenViewModel(ScreenKind.Settings, Strings.Nav_Settings, PlaceholderScreenViewModel.Step("2.11")),
        ];
        _selectedScreen = Screens[0];

        Downloads = downloads;
        Installed = installed;
        if (installed is not null)
        {
            // FR-58: «показать в каталоге».
            // п. 12в: «Подробнее» у ошибки — экран «Журнал».
            installed.ShowJournalRequested += () =>
            {
                if (Screens.OfType<JournalViewModel>().FirstOrDefault() is { } j)
                    SelectedScreen = j;
            };
            installed.ShowInCatalogRequested += name =>
            {
                SelectedScreen = Catalog;
                Catalog.ShowPackage(name);
            };
        }
    }

    private void OnOperationsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        foreach (var o in e.NewItems?.OfType<BackgroundOperation>() ?? [])
            o.PropertyChanged += OnOperationChanged;
        NotifyLanguage();
    }

    private void OnOperationChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BackgroundOperation.IsRunning))
            NotifyLanguage();
    }

    /// <summary>0.4.17: окно пересоздано на другом языке или YakUI закрывается — от общих сервисов отписаться.</summary>
    public void Detach()
    {
        Operations.Items.CollectionChanged -= OnOperationsChanged;
        foreach (var o in Operations.Items)
            o.PropertyChanged -= OnOperationChanged;
        Catalog.Detach();
        Installed?.Detach();
        Downloads?.Detach();
    }

    public InstalledViewModel? Installed { get; }

    /// <summary>FR-38: ход загрузки в нижней строке; null — в тестах.</summary>
    public DownloadsViewModel? Downloads { get; }

    /// <summary>Щелчок по ходу загрузки — раздел «Загрузки».</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ShowDownloads()
    {
        if (Downloads is null)
            return;
        SelectedScreen = Downloads;
        Downloads.AcknowledgeStatus();
    }

    /// <summary>Настройки — тема и язык из шапки сохраняются через них (FR-82, FR-83); null — в тестах.</summary>
    public SettingsViewModel? Settings { get; }

    // ---- Шапка: «RU | EN» и светлая / тёмная тема (FR-82, FR-83, как в RIR) ----

    /// <summary>Язык сменён — приложение пересоздаёт окно на новом языке без перезапуска (задаёт App).</summary>
    public Action? LanguageSwitched { get; set; }

    public bool IsRussian => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";

    public bool IsEnglish => !IsRussian;

    /// <summary>Во время операций язык не меняется (окно пересоздаётся).</summary>
    public bool CanSwitchLanguage => Blocking is null;

    /// <summary>Операция, из-за которой язык сейчас не меняется (только изменения на диске).</summary>
    private BackgroundOperation? Blocking => Operations.Items.FirstOrDefault(o => o.IsRunning && o.BlocksLanguage);

    public string? LanguageReason => Blocking is { } b ? Strings.Hdr_LanguageBusy + " " + b.Title : null;

    private void NotifyLanguage()
    {
        OnPropertyChanged(nameof(CanSwitchLanguage));
        OnPropertyChanged(nameof(LanguageReason));
        SetLanguageCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanSwitchLanguage))]
    private void SetLanguage(string? code)
    {
        var language = code == "en" ? YakUI.Core.Settings.AppLanguage.English : YakUI.Core.Settings.AppLanguage.Russian;
        if ((language == YakUI.Core.Settings.AppLanguage.English) == IsEnglish)
            return;
        if (Settings is { } s)
            s.SelectedLanguage = s.Languages.First(l => l.Language == language);
        YakUI.Core.Localization.UiLanguage.Apply(language);
        LanguageSwitched?.Invoke();
        OnPropertyChanged(nameof(IsRussian));
        OnPropertyChanged(nameof(IsEnglish));
    }

    /// <summary>Тёмная тема сейчас (с учётом «как в Windows» при первом запуске).</summary>
    public bool IsDark
    {
        get
        {
            var theme = Settings?.SelectedTheme.Theme ?? YakUI.Core.Settings.AppTheme.System;
            return theme == YakUI.Core.Settings.AppTheme.Dark
                   || (theme == YakUI.Core.Settings.AppTheme.System && Avalonia.Application.Current?.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark);
        }
    }

    /// <summary>«СВЕТЛАЯ | ТЁМНАЯ» (FR-83, FR-110h).</summary>
    [RelayCommand]
    private void SetTheme(string? code)
    {
        var next = code == "dark" ? YakUI.Core.Settings.AppTheme.Dark : YakUI.Core.Settings.AppTheme.Light;
        if ((next == YakUI.Core.Settings.AppTheme.Dark) == IsDark)
            return;
        if (Settings is { } s)
            s.SelectedTheme = s.Themes.First(t => t.Theme == next);
        else
            AppShell.ApplyTheme(next);
        OnPropertyChanged(nameof(IsDark));
    }

    /// <summary>«Открыть hosts» (14.2); null — в тестах без платформы.</summary>
    public HostsViewModel? Hosts { get; }

    /// <summary>«Показано N» в нижней строке — только на экране каталога.</summary>
    public bool IsCatalogScreen => SelectedScreen.Kind == ScreenKind.Catalog;

    partial void OnSelectedScreenChanged(ScreenViewModel value)
    {
        OnPropertyChanged(nameof(IsCatalogScreen));
        // Профиль мог измениться вне YakUI — при открытии экрана сверяются даты папок (0.4.13).
        if (value.Kind == ScreenKind.Installed)
            Installed?.OnShown(); // 0.4.13: без сканирования, если папки на диске не менялись
        else if (value is JournalViewModel journal)
            journal.Refresh();
        else if (value is SettingsViewModel settings)
            settings.RebuildYak();
    }

    public TargetSelectorViewModel Target { get; }

    public BackgroundOperations Operations { get; }

    public CatalogStatusViewModel CatalogStatus { get; }

    public CatalogViewModel Catalog { get; }

    public ObservableCollection<ScreenViewModel> Screens { get; }

    [ObservableProperty]
    private ScreenViewModel _selectedScreen;

    /// <summary>Перетаскивание файлов в окно (FR-101): импорт на экране «Установленные».</summary>
    /// <summary>FR-106: открыть список или архив «Поделиться»; false — это не список YakUI (обычный импорт).</summary>
    public Func<string, Task<bool>>? OpenShare { get; set; }

    public async Task ImportFilesAsync(IReadOnlyList<string> files)
    {
        if (Installed is null)
            return;
        if (OpenShare is not null)
        {
            var rest = new List<string>();
            foreach (var f in files)
            {
                if (!await OpenShare(f))
                    rest.Add(f);
            }

            files = rest;
            if (files.Count == 0)
                return;
        }

        SelectedScreen = Installed;
        await Installed.ImportAsync(files);
    }

    /// <summary>
    /// Ссылка «Food4Rhino» в строке состояния: выбран пакет в каталоге — поиск этого пакета на Food4Rhino, нет — главная (FR-100).
    /// </summary>
    [RelayCommand]
    private void OpenFood4Rhino() => Catalog.Card.OpenFood4RhinoCommand.Execute(null);

    /// <summary>FR-100a: «RhinoPackages ↗» в нижней строке — главная rhinopackages.github.io.</summary>
    [RelayCommand]
    private void OpenRhinoPackages() => Catalog.Card.OpenUrl(PackageCardViewModel.RhinoPackagesHome);

    /// <summary>Открыть «Настройки» (левая панель; кнопки ⚙ больше нет).</summary>
    [RelayCommand]
    private void OpenSettings() => SelectedScreen = Screens.First(s => s.Kind == ScreenKind.Settings);
}
