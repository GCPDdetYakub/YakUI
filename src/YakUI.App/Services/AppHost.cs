using Microsoft.Extensions.DependencyInjection;
using YakUI.App.Resources;
using YakUI.App.ViewModels;
using YakUI.Core.Hosts;
using YakUI.Core.Api;
using YakUI.Core.Archive;
using YakUI.Core.Catalog;
using YakUI.Core.Cli;
using YakUI.Core.Compat;
using YakUI.Core.Downloads;
using YakUI.Core.Icons;
using YakUI.Core.Install;
using YakUI.Core.Logging;
using YakUI.Core.Platform;
using YakUI.Core.Settings;
using YakUI.Core.Storage;
using YakUI.Core.Targets;
using YakUI.Core.Tools;
using YakUI.Platform.Windows;

namespace YakUI.App.Services;

/// <summary>Сохранение выбранного пункта списка Rhino в <c>settings.json</c> (FR-81f).</summary>
public sealed class SettingsTargetSelectionStore : ITargetSelectionStore
{
    private readonly AppSettings _settings;
    private readonly SettingsStore _store;

    public SettingsTargetSelectionStore(AppSettings settings, SettingsStore store)
    {
        _settings = settings;
        _store = store;
    }

    public (string? Key, int? ServiceRelease) Load() => (_settings.LastTargetKey, _settings.LastServiceRelease);

    public void Save(string key, int? serviceRelease)
    {
        if (_settings.LastTargetKey == key && _settings.LastServiceRelease == serviceRelease)
            return;
        _settings.LastTargetKey = key;
        _settings.LastServiceRelease = serviceRelease;
        _store.Save(_settings);
    }
}

/// <summary>
/// Корень композиции GUI: платформа, настройки, база, журнал, лог, ядро и ViewModel.
/// Быстрая часть запуска (поиск Rhino, состав списка) — синхронно; проверка yak — фоновой операцией.
/// </summary>
public sealed class AppHost : IDisposable
{
    /// <summary>
    /// 0.4.17: сервисы одни на всё время работы (база, сеть, каталог, операции, yak); пересоздаётся при смене языка
    /// только слой окна — ViewModel и то, что на них ссылается.
    /// </summary>
    private static readonly HashSet<Type> UiTypes =
    [
        typeof(CatalogStatusViewModel), typeof(ICatalogSource), typeof(IPackageCardSource), typeof(CatalogViewModel),
        typeof(IInstalledSource), typeof(InstalledViewModel), typeof(ProfileWatchService), typeof(Rescanner),
        typeof(IUninstallBackend), typeof(CustomPathService), typeof(ILifecycleBackend), typeof(LifecycleCoordinator),
        typeof(UninstallCoordinator), typeof(PluginSwitches), typeof(RhinoNotes),
        typeof(PackageLifecycle), // 0.4.23: задаёт вопросы через PluginSwitches — служба слоя окна
        typeof(IDialogService), typeof(IDownloadsSource), typeof(DownloadsViewModel),
        typeof(TargetSelectorViewModel), typeof(IJournalSource), typeof(JournalViewModel), typeof(IFirstRunBackend),
        typeof(ISettingsBackend), typeof(IHostsDialogs), typeof(HostsViewModel), typeof(SettingsViewModel),
        typeof(YakUiUpdatesViewModel), typeof(MainWindowViewModel),
    ];

    private readonly IServiceCollection _registrations;
    private readonly ServiceProvider _core;
    private ServiceProvider _ui;
    private ServiceProvider? _previousUi;

    private AppHost(IServiceCollection registrations)
    {
        _registrations = registrations;
        var core = new ServiceCollection();
        foreach (var d in registrations.Where(d => !UiTypes.Contains(d.ServiceType)))
            ((ICollection<ServiceDescriptor>)core).Add(d);
        _core = core.BuildServiceProvider();
        _ui = BuildUi();
    }

    /// <summary>Слой окна: свои ViewModel, остальное — из общих сервисов. Не освобождается (иначе закрыл бы общие сервисы).</summary>
    private ServiceProvider BuildUi()
    {
        var s = new ServiceCollection();
        foreach (var d in _registrations)
        {
            if (UiTypes.Contains(d.ServiceType))
                ((ICollection<ServiceDescriptor>)s).Add(d);
            else
                s.AddSingleton(d.ServiceType, _ => _core.GetRequiredService(d.ServiceType));
        }

        return s.BuildServiceProvider();
    }

    public T Get<T>() where T : notnull => _ui.GetRequiredService<T>();

    /// <summary>Службы, которые не создаются: свои — в основном контейнере, остальные — в слое окна (проверяет тест).</summary>
    internal IReadOnlyList<string> Unresolvable()
    {
        var bad = new List<string>();
        foreach (var type in _registrations.Select(d => d.ServiceType).Distinct())
        {
            try
            {
                (UiTypes.Contains(type) ? _ui : _core).GetRequiredService(type);
            }
            catch (InvalidOperationException e)
            {
                bad.Add($"{type.Name}: {e.Message}");
            }
        }

        return bad;
    }

    /// <param name="platform">Платформа; null — настоящая Windows (в тестах — временная папка данных и без реестра).</param>
    /// <param name="apiHandler">Ответы сервера Yak в тестах; null — сеть.</param>
    /// <param name="filesHandler">Файлы .yak и иконки в тестах; null — сеть.</param>
    /// <param name="dialogs">Ответы на вопросы в тестах; null — окна.</param>
    public static AppHost Create(IUiDispatcher ui, WindowsPlatform? platform = null, HttpMessageHandler? apiHandler = null,
        HttpMessageHandler? filesHandler = null, IDialogService? dialogs = null)
    {
        platform ??= new WindowsPlatform();
        var settingsStore = new SettingsStore(platform.Paths.ConfigDirectory);
        var settings = settingsStore.Load();
        var log = new FileLog(Path.Combine(platform.Paths.DataDirectory, "logs"), FileLog.ParseLevel(settings.LogLevel));
        // FR-90: строка запуска — версия, вариант, папка данных, путь к программе; запуск из пакета — с предупреждением (21.9).
        var environment = new AppEnvironment(Core.AppInfo.Version,
            AppEnvironment.DetectVariant(AppContext.BaseDirectory, platform.Paths.IsPortable),
            Environment.ProcessPath ?? AppContext.BaseDirectory, platform.Paths.DataDirectory, platform.Paths.ConfigDirectory,
            log.LogsDirectory, platform.Paths.IsPortable ? null : WindowsPackageContext.DetectRedirectingPackage(platform.Paths.DataDirectory));
        log.Info(environment.StartLine());
        // FR-110g: ширины столбцов таблиц — в настройках.
        YakUI.App.Controls.TableColumns.Load = key => settings.ColumnWidths?.GetValueOrDefault(key);
        YakUI.App.Controls.TableColumns.Save = (key, widths) =>
        {
            settings.ColumnWidths ??= new Dictionary<string, double[]>(StringComparer.Ordinal);
            settings.ColumnWidths[key] = widths;
            settingsStore.Save(settings);
        };
        // FR-57b: мьютекс RIR_PluginManager на время изменений в packages / Libraries / UserObjects.
        RirLock.Acquire = YakUI.Platform.Windows.WindowsNamedMutex.Acquire;
        // FR-14b: Rhino запрещает yak выход в интернет (SOFTWARE\McNeel\DisableInternetAccess) — только чтение, при запуске.
        var yakInternetProblem = YakUI.Core.Tools.RhinoInternetPolicy.Problem(platform.Registry);
        if (yakInternetProblem is not null)
            log.Warning(yakInternetProblem);

        var s = new ServiceCollection();
        s.AddSingleton(platform);
        s.AddSingleton(environment);
        s.AddSingleton<IPlatformPaths>(platform.Paths);
        s.AddSingleton(settingsStore);
        s.AddSingleton(settings);
        s.AddSingleton(sp => new ManualBindingStore(settings, () => sp.GetRequiredService<SettingsStore>().Save(settings)));
        s.AddSingleton<IAppLog>(log);
        s.AddSingleton(ui);
        s.AddSingleton(_ =>
        {
            var db = YakUiDatabase.Open(platform.Paths.DatabasePath(), new DatabaseOpenOptions
            {
                OpenLogPath = Path.Combine(platform.Paths.DataDirectory, "logs", "db-open.log"), // 21.7
                Caller = "App",
            });
            if (db.QuarantinedPath is not null)
                log.Warning($"База повреждена ({db.QuarantineReason}); отложена в {db.QuarantinedPath}, создана новая. Кэш каталога будет построен заново.");
            // Реестр установок, закрепления, скачанные yak и загрузки переживают карантин базы (21.7).
            var restored = DurableState.Attach(db, platform.Paths.DataDirectory);
            if (restored.Count > 0)
                log.Info($"Из копии вне базы восстановлено: {string.Join(", ", restored.Select(r => $"{r.Key} — {r.Value}"))}.");
            FileParseCache.Store = new SqliteFileParseStore(db); // 0.4.12: разбор .ghuser / .gha — по изменённым файлам
            return db;
        });
        s.AddSingleton(sp => new OperationJournal(sp.GetRequiredService<YakUiDatabase>()));
        s.AddSingleton(_ => new DotNetRuntimeTable(settings.DotNetRuntimes!));
        s.AddSingleton(sp => new RhinoDiscovery(platform.Registry, platform.FileSystem, platform.Paths, sp.GetRequiredService<DotNetRuntimeTable>(), settings.ReleaseTypeRules));
        s.AddSingleton(sp => new YakCli(platform.Processes, sp.GetRequiredService<OperationJournal>()));
        s.AddSingleton(sp => new YakDownloadRegistry(sp.GetRequiredService<YakUiDatabase>()));
        s.AddSingleton(sp => new YakToolLibrary(platform.FileSystem, platform.Paths, platform.Signatures, platform.DotNet, sp.GetRequiredService<YakCli>(), settings)
        {
            TrustedDownload = sp.GetRequiredService<YakDownloadRegistry>().IsTrusted, // FR-17: неподписанный, скачанный YakUI
        });
        s.AddSingleton(_ => new YakApiClient(new YakApiOptions { BaseUri = new Uri(settings.ApiBaseUrl!), MaxParallelism = settings.ApiParallelism }, apiHandler));
        s.AddSingleton(sp => new CatalogService(sp.GetRequiredService<YakApiClient>(), sp.GetRequiredService<YakUiDatabase>(), TimeSpan.FromMinutes(settings.CatalogIndexTtlMinutes)));
        s.AddSingleton(sp => new CatalogCrawler(sp.GetRequiredService<CatalogService>(), new CrawlerOptions { MaxConcurrency = settings.ApiParallelism }, log));
        s.AddSingleton<CatalogStatusViewModel>();
        s.AddSingleton(_ => new InstalledVersions(new ProfileScanner(platform.FileSystem, log)));
        s.AddSingleton<TargetsHolder>();
        s.AddSingleton<ICatalogSource>(sp => new CatalogSource(sp));
        s.AddSingleton(sp => new YakInspectionService(sp.GetRequiredService<YakUiDatabase>(), filesHandler, log));
        s.AddSingleton(sp => new FileCompat(
            url => sp.GetRequiredService<YakInspectionService>().AssembliesOf(url),
            (url, file, ct) => sp.GetRequiredService<YakInspectionService>().InspectAsync(url, file, ct),
            sp.GetRequiredService<DotNetRuntimeTable>().Resolve));
        s.AddSingleton<IPackageCardSource>(sp => new PackageCardSource(sp));
        s.AddSingleton(sp => new IconService(
            Path.Combine(platform.Paths.DataDirectory, "icons"),
            settings.ResolveDownloadsDirectory(platform.Paths.DataDirectory),
            handler: filesHandler,
            log: log,
            journal: sp.GetRequiredService<OperationJournal>(),
            scaler: platform.Images)
        {
            ServerBaseUrl = settings.ApiBaseUrl, // FR-34d (1а): эндпоинт _icon
        });
        s.AddSingleton(sp => new IconLoader(sp.GetRequiredService<IconService>(), maxParallel: 4, log));
        s.AddSingleton<IIconProvider>(sp => new IconProvider(sp.GetRequiredService<IconLoader>(), sp.GetRequiredService<IUiDispatcher>(), sp.GetRequiredService<IconService>()));
        s.AddSingleton(_ => new FavoritesService(settings, () => settingsStore.Save(settings)));
        s.AddSingleton(sp =>
        {
            var vm = ActivatorUtilities.CreateInstance<CatalogViewModel>(sp);
            vm.Card.ConfirmMany = (title, text) => sp.GetRequiredService<IDialogService>().ConfirmAsync(title, text, Strings.Cat_Install);
            InstalledViewModel.CatalogFilenames = (n, v) => sp.GetRequiredService<CatalogService>().CachedFilenames(n, v); // FR-106: имя .yak в архиве
        InstallOptionsViewModel.UrlOpener = u => sp.GetRequiredService<WindowsPlatform>().Urls.TryOpen(u);
            vm.CardWidth = CatalogViewModel.ClampCardWidth(settings.CatalogCardWidth ?? CatalogViewModel.DefaultCardWidth);
            // FR-110a: вид «плитки / список» запоминается.
            vm.ViewMode = Enum.TryParse<CatalogViewMode>(settings.CatalogView, out var mode) ? mode : CatalogViewMode.Tiles;
            vm.ViewModeChanged = m =>
            {
                settings.CatalogView = m.ToString();
                sp.GetRequiredService<SettingsStore>().Save(settings);
            };
            // FR-22: галочки фильтров восстанавливаются и сохраняются.
            vm.SetRhinoMajors(settings.RhinoMajors ?? [6, 7, 8, 9]); // FR-81b
            vm.CheckedFilters = settings.CatalogFilters ?? new List<string>();
            vm.FiltersSaved = names =>
            {
                settings.CatalogFilters = names.ToList();
                sp.GetRequiredService<SettingsStore>().Save(settings);
            };
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(CatalogViewModel.CardWidth) && settings.CatalogCardWidth != vm.CardWidth)
                {
                    settings.CatalogCardWidth = vm.CardWidth;
                    sp.GetRequiredService<SettingsStore>().Save(settings);
                }
            };
            return vm;
        });
        s.AddSingleton(sp => new InstalledPackagesService(new ProfileScanner(platform.FileSystem, log), sp.GetRequiredService<YakToolLibrary>()));
        s.AddSingleton(sp => new InstalledOverviewService(platform.FileSystem, sp.GetRequiredService<InstalledPackagesService>(), platform.RhinoProcesses,
            () => sp.GetRequiredService<PendingRemovals>().All()));
        s.AddSingleton<IInstalledSource>(sp => new InstalledSource(sp));
        s.AddSingleton(sp =>
        {
            var installed = new InstalledViewModel(sp.GetRequiredService<IInstalledSource>(), sp.GetRequiredService<TargetSelectorViewModel>(),
            sp.GetRequiredService<IIconProvider>(), sp.GetRequiredService<IUiDispatcher>(), sp.GetRequiredService<UninstallCoordinator>(),
            sp.GetRequiredService<LifecycleCoordinator>(), sp.GetRequiredService<CustomPathService>(),
            () => AppShell.PickFileAsync(Strings.Imp_Title, "Rhino / Grasshopper", "*.yak;*.zip;*.gha;*.ghpy;*.ghuser;*.rhp;*.rhi"),
            () => AppShell.PickFolderAsync(Strings.Imp_AddFolder), sp.GetRequiredService<FavoritesService>(), sp.GetRequiredService<InstallProgressTracker>(),
            // FR-57: плагины вне реестра — в Корзину; при запущенном Rhino — нельзя.
            new LoosePluginRemover(platform.RecycleBin, sp.GetRequiredService<IDialogService>(),
                () => sp.GetRequiredService<TargetsHolder>().Targets.Any(t => platform.RhinoProcesses.FindRunning(t.InstallPath).Count > 0),
                sp.GetRequiredService<OperationJournal>(), log))
            {
                Notes = sp.GetRequiredService<RhinoNotes>(),
                Switches = sp.GetRequiredService<PluginSwitches>(),
            };
            installed.UpdatesChecked += () => _ = sp.GetRequiredService<CatalogViewModel>().ReloadAsync();
            installed.ViewMode = Enum.TryParse<CatalogViewMode>(settings.InstalledView, out var mode) ? mode : CatalogViewMode.Tiles;
            installed.PickSaveFile = AppShell.PickSaveFileAsync; // FR-106
            installed.CopyText = AppShell.CopyToClipboardAsync;
            if (settings.InstalledSplit is { } split)
                installed.PackagesShare = split;
            installed.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(InstalledViewModel.ViewMode))
                {
                    settings.InstalledView = installed.ViewMode.ToString();
                    sp.GetRequiredService<SettingsStore>().Save(settings);
                }
                else if (e.PropertyName == nameof(InstalledViewModel.PackagesShare))
                {
                    settings.InstalledSplit = installed.PackagesShare; // FR-55b: ширина панелей запоминается
                    sp.GetRequiredService<SettingsStore>().Save(settings);
                }
            };
            return installed;
        });
        s.AddSingleton(sp => new Downloader(settings.ResolveDownloadsDirectory(platform.Paths.DataDirectory),
            new DownloadRegistry(sp.GetRequiredService<YakUiDatabase>()), filesHandler, log, journal: sp.GetRequiredService<OperationJournal>()));
        s.AddSingleton(sp =>
        {
            // FR-38: недокачанные и неудачные загрузки прошлого запуска — обратно в очередь.
            var queue = new DownloadQueue(sp.GetRequiredService<Downloader>());
            queue.Restore();
            return queue;
        });
        s.AddSingleton(sp => new RemoteFileChecker(filesHandler, journal: sp.GetRequiredService<OperationJournal>(), log: log));
        s.AddSingleton(sp => new InstallRegistry(sp.GetRequiredService<YakUiDatabase>()));
        // FR-37c: файлы для установки — из загрузок пользователя или во временную папку cache\yak (удаляются после успеха).
        s.AddSingleton(sp => new InstallFiles(sp.GetRequiredService<Downloader>(),
            new Downloader(Path.Combine(platform.Paths.DataDirectory, "cache", "yak"), registry: null, filesHandler, log, journal: sp.GetRequiredService<OperationJournal>()), log));
        s.AddSingleton(sp => new StandardInstaller(sp.GetRequiredService<YakToolLibrary>(), sp.GetRequiredService<YakCli>(),
            new ProfileScanner(platform.FileSystem, log), sp.GetRequiredService<InstallRegistry>(), platform.RhinoProcesses,
            sp.GetRequiredService<OperationJournal>(), log));
        s.AddSingleton(sp => new StandardUninstaller(sp.GetRequiredService<YakToolLibrary>(), sp.GetRequiredService<YakCli>(),
            new ProfileScanner(platform.FileSystem, log), sp.GetRequiredService<InstallRegistry>(), platform.RhinoProcesses,
            sp.GetRequiredService<OperationJournal>(), log));
        s.AddSingleton(sp => new ProfileWatchService(platform.Watcher, () => sp.GetRequiredService<AppHost.Rescanner>().Rescan("изменения на диске (наблюдатель)", force: false), log));
        s.AddSingleton(sp => new Rescanner(sp));
        s.AddSingleton<IUninstallBackend>(sp => new UninstallBackend(sp));
        s.AddSingleton(sp => new CustomInstaller(sp.GetRequiredService<InstallRegistry>(), platform.RhinoProcesses, platform.MarkOfTheWeb,
            sp.GetRequiredService<PendingRemovals>(), sp.GetRequiredService<OperationJournal>(),
            rhinoInstallPaths: () => sp.GetRequiredService<TargetsHolder>().Targets.Select(t => t.InstallPath))
        {
            // FR-57b: X.ghlink.off держит только живой Revit (тот же PID и время запуска, этот компьютер).
            OffHeldBy = off =>
            {
                var rir = RirJournal.Read(RirJournal.DefaultPath(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)));
                var e = rir.Entries.FirstOrDefault(x => string.Equals(Path.GetFullPath(x.OffPath), Path.GetFullPath(off), StringComparison.OrdinalIgnoreCase));
                var probe = platform.RhinoProcesses;
                return e is not null && (e.Computer is null || string.Equals(e.Computer, Environment.MachineName, StringComparison.OrdinalIgnoreCase)) && probe.IsAlive(e.Pid, e.ProcessStart)
                    ? (e.RevitYear is { } y ? "Revit " + y : "Revit")
                    : null;
            },
        });
        s.AddSingleton(sp => new CustomPathService(new CustomPathDeps(
            sp.GetRequiredService<CustomInstaller>(), sp.GetRequiredService<StandardInstaller>(), sp.GetRequiredService<InstallRegistry>(),
            new ProfileScanner(platform.FileSystem, log), sp.GetRequiredService<IPackageFiles>(), platform.FileSystem, platform.MarkOfTheWeb,
            platform.RhinoInstaller, sp.GetRequiredService<IDialogService>(), settings, () => sp.GetRequiredService<SettingsStore>().Save(settings),
            () => sp.GetRequiredService<TargetsHolder>().Targets, AppShell.ShowInstallOptionsAsync,
            async (work, title) =>
            {
                Exception? error = null;
                using (sp.GetRequiredService<ProfileWatchService>().Suppress())
                {
                    await sp.GetRequiredService<BackgroundOperations>().RunAsync(title, async ctx =>
                    {
                        try
                        {
                            await work(ctx.Token).ConfigureAwait(false);
                        }
                        catch (Exception e)
                        {
                            error = e;
                            throw;
                        }
                    }, cancellable: false).ConfigureAwait(false);
                }

                if (error is not null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
            },
            () => sp.GetRequiredService<Rescanner>().Rescan(),
            path => platform.Folders.Open(path),
            () => AppShell.PickFolderAsync(Strings.Set_PickRoot), AppShell.CopyToClipboardAsync)
        {
            // FR-101b: сторонний плагин как пакет — YakUI раскладывает сам, без yak.
            Packages = sp.GetRequiredService<ThirdPartyPackageInstaller>(),
            Switches = sp.GetRequiredService<PluginSwitches>(),
            Suitable = (versions, t, ct) => sp.GetRequiredService<PackageLifecycle>().BestSuitableAsync(versions, t.Release, null, ct),
            Recycle = path => platform.RecycleBin.Recycle(path),
            YakFor = major => sp.GetRequiredService<YakToolLibrary>().SelectFor(major),
            InCatalog = name => sp.GetRequiredService<CatalogService>().LoadSnapshot().ByName.ContainsKey(name),
            // FR-101c: .yak пакета каталога — по SHA-256 загрузки YakUI или по имени, версии и размеру дистрибутива на сервере.
            Recognizer = new YakFileRecognizer(() => sp.GetRequiredService<CatalogService>().LoadSnapshot(),
                sha => new DownloadRegistry(sp.GetRequiredService<YakUiDatabase>()).FindBySha256(sha) is [var d, ..] ? d.Tag ?? "" : null,
                (url, ct) => sp.GetRequiredService<RemoteFileChecker>().SizeAsync(url, ct)),
            WorkDirectory = Path.Combine(platform.Paths.DataDirectory, "cache", "import"),
            Log = log,
        })
        {
            Progress = sp.GetRequiredService<InstallProgressTracker>(), // FR-84a: и для своей папки
        });
        s.AddSingleton(sp => new ThirdPartyPackageInstaller(sp.GetRequiredService<StandardInstaller>(), sp.GetRequiredService<InstallRegistry>(),
            platform.MarkOfTheWeb, sp.GetRequiredService<OperationJournal>())
        {
            YakInternetProblem = yakInternetProblem,
            IsRunning = t => platform.RhinoProcesses.FindRunning(t.InstallPath).Count > 0,
        });
        s.AddSingleton(sp => new PluginSwitches(new PluginSwitchesDeps(sp.GetRequiredService<IDialogService>(), sp.GetRequiredService<IUiDispatcher>(),
            sp.GetRequiredService<InstallRegistry>(), settings, () => sp.GetRequiredService<SettingsStore>().Save(settings),
            async (t, ct) => sp.GetRequiredService<InstalledViewModel>().OverviewOf(t.Release) ?? await sp.GetRequiredService<IInstalledSource>().GetAsync(t, ct).ConfigureAwait(false),
            (t, ct) => InstallGrasshopper2Async(sp, t, ct),
            () => sp.GetRequiredService<TargetsHolder>().Targets.Any(t => platform.RhinoProcesses.FindRunning(t.InstallPath).Count > 0),
            new Gh2PluginList(Gh2PluginList.DefaultPath(platform.Paths.GrasshopperLibraries), Path.Combine(platform.Paths.DataDirectory, "backups")),
            Path.Combine(platform.Paths.DataDirectory, "cache", "import"), sp.GetRequiredService<OperationJournal>(), log, platform.MarkOfTheWeb)));
        s.AddSingleton(sp => new RhinoNotes(
            release => sp.GetRequiredService<TargetsHolder>().Targets.Any(t => (release is null || t.Release == release) && platform.RhinoProcesses.FindRunning(t.InstallPath).Count > 0),
            sp.GetRequiredService<PluginSwitches>().ListOutcome, () => sp.GetRequiredService<Rescanner>().Rescan("Rhino закрыт", force: true)));
        s.AddSingleton(sp => new PinRegistry(sp.GetRequiredService<YakUiDatabase>()));
        s.AddSingleton(sp => new PendingRemovals(sp.GetRequiredService<YakUiDatabase>(), platform.RhinoProcesses, sp.GetRequiredService<OperationJournal>()));
        s.AddSingleton(sp => new VersionChanger(sp.GetRequiredService<StandardInstaller>(), new ProfileScanner(platform.FileSystem, log),
            sp.GetRequiredService<InstallRegistry>(), platform.RhinoProcesses, sp.GetRequiredService<OperationJournal>(), log,
            sp.GetRequiredService<PendingRemovals>()));
        s.AddSingleton<IPackageFiles>(sp => new PackageFiles(sp));
        s.AddSingleton(sp => new InstallProgressTracker(sp.GetRequiredService<IUiDispatcher>(), sp.GetRequiredService<OperationJournal>()));
        s.AddSingleton(sp => new PackageLifecycle(sp.GetRequiredService<IPackageFiles>(), sp.GetRequiredService<VersionChanger>(),
            new ProfileScanner(platform.FileSystem, log), sp.GetRequiredService<PinRegistry>(), sp.GetRequiredService<OperationJournal>())
        {
            Compat = sp.GetRequiredService<FileCompat>(),
            Progress = sp.GetRequiredService<InstallProgressTracker>(), // FR-84a: ход обновления и «Обновить всё» в строках
            // FR-57f, п. 7: новая версия может принести часть для Grasshopper 2 — вопрос и при обновлении.
            AskBeforeChange = (r, ct) => sp.GetRequiredService<PluginSwitches>().BeforeUpdateAsync(r, ct),
            AfterChange = (t, r) => sp.GetRequiredService<PluginSwitches>().AfterUpdate(t, r),
        });
        s.AddSingleton(_ => new RhinoAutoUpdateReader(platform.FileSystem, platform.Paths));
        s.AddSingleton<ILifecycleBackend>(sp => new LifecycleBackend(sp));
        s.AddSingleton<LifecycleCoordinator>();
        s.AddSingleton<UninstallCoordinator>();
        s.AddSingleton<IDialogService>(_ => dialogs ?? new AvaloniaDialogService());
        s.AddSingleton<IDownloadsSource>(sp => new DownloadsSource(sp));
        s.AddSingleton<DownloadsViewModel>();
        s.AddSingleton<ITargetSelectionStore, SettingsTargetSelectionStore>();
        s.AddSingleton<BackgroundOperations>();
        s.AddSingleton<TargetSelectorViewModel>();
        s.AddSingleton<IJournalSource>(sp => new JournalSource(sp));
        s.AddSingleton<JournalViewModel>();
        s.AddSingleton(sp => new YakService(sp.GetRequiredService<YakToolLibrary>(),
            () => new YakDownloader(platform.Paths, platform.Signatures, platform.MarkOfTheWeb, sp.GetRequiredService<YakCli>(),
                sp.GetRequiredService<YakDownloadRegistry>(), journal: sp.GetRequiredService<OperationJournal>(), log: log),
            () => new YakUpdateChecker(journal: sp.GetRequiredService<OperationJournal>()),
            sp.GetRequiredService<BackgroundOperations>(), settings, () => sp.GetRequiredService<SettingsStore>().Save(settings),
            () => sp.GetRequiredService<TargetsHolder>().Targets, log));
        s.AddSingleton<IFirstRunBackend>(sp => new FirstRunBackend(sp));
        s.AddSingleton<ISettingsBackend>(sp => new SettingsBackend(sp));
        s.AddSingleton(sp => new HostsSession(platform.Hosts.HostsPath, platform.Paths.DataDirectory, sp.GetRequiredService<OperationJournal>()));
        s.AddSingleton<IHostsDialogs, AvaloniaHostsDialogs>();
        s.AddSingleton(sp => new HostsViewModel(platform.Hosts, sp.GetRequiredService<HostsSession>(), settings,
            () => sp.GetRequiredService<SettingsStore>().Save(settings), sp.GetRequiredService<IDialogService>(),
            sp.GetRequiredService<IHostsDialogs>(), sp.GetRequiredService<IUiDispatcher>(), sp.GetRequiredService<OperationJournal>()));
        s.AddSingleton(sp =>
        {
            var vm = ActivatorUtilities.CreateInstance<SettingsViewModel>(sp);
            vm.Updates = sp.GetRequiredService<YakUiUpdatesViewModel>(); // NFR-01a: «Проверить обновления» и галочка
            return vm;
        });
        // NFR-01a: проверка новой версии YakUI через GitHub Releases.
        s.AddSingleton(sp => new YakUiUpdatesViewModel(
            async ct =>
            {
                using var checker = new YakUiUpdateChecker();
                return await checker.FindNewerAsync(Core.AppInfo.Version, ct).ConfigureAwait(false);
            },
            settings, () => sp.GetRequiredService<SettingsStore>().Save(settings),
            url => sp.GetRequiredService<WindowsPlatform>().Urls.TryOpen(url), sp.GetRequiredService<IUiDispatcher>(), log));
        s.AddSingleton(sp =>
        {
            var vm = ActivatorUtilities.CreateInstance<MainWindowViewModel>(sp);
            vm.Updates = sp.GetRequiredService<YakUiUpdatesViewModel>();
            vm.OpenShare = file => OpenShareAsync(sp, file); // FR-106: список или архив «Поделиться»
            return vm;
        });

        s.AddSingleton<InstalledNames>();
        return new AppHost(s);
    }

    /// <summary>
    /// FR-106: перетащенный <c>.txt</c> со списком YakUI или <c>.zip</c> с <c>plugins.txt</c> — окно «Открыть список».
    /// Архив распаковывается (zip-slip, лимиты) в <c>cache\share</c>; false — это не список YakUI (обычный импорт).
    /// </summary>
    private static async Task<bool> OpenShareAsync(IServiceProvider sp, string file)
    {
        string? text = null;
        var isZip = file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
        if (file.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) && File.Exists(file))
            text = await File.ReadAllTextAsync(file);
        else if (isZip && File.Exists(file))
            text = ShareList.ReadArchiveList(file);
        if (text is null || ShareList.Parse(text) is not { } parsed)
            return false;

        string? extracted = null;
        if (isZip)
        {
            var platform = sp.GetRequiredService<WindowsPlatform>();
            extracted = Path.Combine(platform.Paths.DataDirectory, "cache", "share", Guid.NewGuid().ToString("N"));
            try
            {
                await Task.Run(() => ShareList.ExtractArchive(file, extracted));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                sp.GetRequiredService<IAppLog>().Error($"Архив «Поделиться» {file}: {e.Message}", e);
                return false;
            }
        }

        string? FileFor(ShareEntry e)
        {
            if (extracted is null)
                return null;
            if (e.Kind == ShareKind.LocalPackage)
                return Directory.Exists(Path.Combine(extracted, "packages"))
                    ? Directory.EnumerateFiles(Path.Combine(extracted, "packages"), "*.yak")
                        .FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).StartsWith(ThirdPartyPlugin.SafeName(e.Name) + "-", StringComparison.OrdinalIgnoreCase))
                    : null;
            if (e.Kind == ShareKind.Manual)
            {
                var dir = Path.Combine(extracted, "manual", ThirdPartyPlugin.SafeName(e.Name));
                return Directory.Exists(dir) ? dir : null;
            }

            return null;
        }

        var installed = sp.GetRequiredService<InstalledViewModel>();
        var catalog = sp.GetRequiredService<CatalogViewModel>();
        var target = sp.GetRequiredService<TargetSelectorViewModel>();
        var rows = parsed.Entries.Select(e => new ShareRowViewModel(e, FileFor(e))).ToList();
        var vm = new ShareOpenViewModel(file, parsed.RhinoMajor, rows,
            async e => target.CurrentRelease is { } release
                ? await catalog.Card.InstallByNameAsync(e.Name, e.Version, release)
                : Strings.Cat_BulkNoTarget,
            async path =>
            {
                installed.ActionMessage = null;
                await installed.ImportAsync([path]); // .yak — FR-101c; папка manual — три режима FR-101b
                return installed.ActionMessage;
            },
            () => catalog.Card.OpenFood4RhinoCommand.Execute(null));
        try
        {
            await AppShell.ShowShareOpenAsync(vm);
        }
        finally
        {
            // Распакованный архив нужен только пока открыто окно; остатки (сбой, закрытие YakUI) — при запуске.
            if (extracted is not null)
                DeleteShareCache(extracted, sp.GetRequiredService<IAppLog>());
        }

        installed.Refresh("установка из общего архива", force: true);
        return true;
    }

    /// <summary>Папка распакованного архива «Поделиться» (её создаёт только YakUI); ошибка — в журнал, без исключения.</summary>
    private static void DeleteShareCache(string path, IAppLog log)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Info($"cache\\share: не удалось удалить {path}: {e.Message}");
        }
    }

    /// <summary>Во время установки, удаления и смены версии — нет: их итог обрабатывает сама операция.</summary>
    private void CheckGrasshopper2List()
    {
        if (IsStopping || !_gh2Check.IsCompleted || Get<BackgroundOperations>().Items.Any(o => o.IsRunning && o.BlocksLanguage))
            return;
        var (switches, gate, overview, log) = (Get<PluginSwitches>(), Get<InstalledNames>().ScanGate, Get<InstalledOverviewService>(), Get<IAppLog>());
        _gh2Check = Task.Run(async () =>
        {
            try
            {
                await switches.CatchUpAsync(_targets, async t =>
                {
                    await gate.WaitAsync().ConfigureAwait(false); // один скан за раз
                    try
                    {
                        FileParseCache.Cancellation = CancellationToken.None;
                        return overview.GetFolders(t).Items;
                    }
                    finally
                    {
                        gate.Release();
                    }
                }).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                log.Error($"Список плагинов Grasshopper 2 после закрытия Rhino: {e.Message}", e);
            }
        });
    }

    private IReadOnlyList<RhinoTarget> _targets = [];
    private int _crawling;
    private Avalonia.Threading.DispatcherTimer? _statusTimer;
    private static readonly TimeSpan Gh2CheckInterval = TimeSpan.FromSeconds(3);
    private Avalonia.Threading.DispatcherTimer? _gh2Timer;
    private Task _gh2Check = Task.CompletedTask;
    private bool _disposed;

    private bool IsStopping => _disposed || Get<BackgroundOperations>().IsStopping;

    /// <summary>Поиск Rhino, состав списка Rhino, затем фоновые проверка yak-инструментов и построение кэша каталога.</summary>
    public void Start()
    {
        var log = Get<IAppLog>();
        var settings = Get<AppSettings>();
        _targets = Get<RhinoDiscovery>().Discover();
        foreach (var t in _targets)
            log.Info($"Найден {t.DisplayName}: {t.InstallPath}");

        Get<TargetsHolder>().Targets = _targets;
        AppShell.ApplyTheme(settings.Theme); // FR-83

        // FR-106: остатки распакованных архивов «Поделиться» прошлых запусков.
        var shareCache = Path.Combine(Get<WindowsPlatform>().Paths.DataDirectory, "cache", "share");
        if (Directory.Exists(shareCache))
        {
            foreach (var dir in Directory.EnumerateDirectories(shareCache))
                DeleteShareCache(dir, log);
        }

        // FR-37c: остатки неудачных установок прошлого сеанса.
        var leftovers = Get<InstallFiles>().CleanCache();
        if (leftovers > 0)
            log.Info($"Временная папка установки: удалено файлов от прошлого сеанса — {leftovers}.");

        StartUi();

        // FR-21a: надпись «… назад» — раз в минуту.
        _statusTimer = new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMinutes(1), Avalonia.Threading.DispatcherPriority.Background,
            (_, _) => Get<CatalogStatusViewModel>().Tick(DateTimeOffset.Now));
        _statusTimer.Start();

        // FR-57f (0.4.24): Rhino закрыли — заменить пути в списке Grasshopper 2, пока его не запустили снова.
        _gh2Timer = new Avalonia.Threading.DispatcherTimer(Gh2CheckInterval, Avalonia.Threading.DispatcherPriority.Background, (_, _) => CheckGrasshopper2List());
        _gh2Timer.Start();
        _ = CrawlAsync(force: false);
        StartYakCheck(settings, log);
    }

    /// <summary>То, что привязано к окну: при запуске и после смены языка.</summary>
    private void StartUi()
    {
        var ui = Get<IUiDispatcher>();
        RebuildTargetList();
        ShowCatalogState(offline: false);

        // 14.2: наблюдение за hosts (FR-89g) и восстановление после сбоя или отказа от UAC (FR-89f).
        var hosts = Get<HostsViewModel>();
        _hostsWatch?.Dispose();
        _hostsWatch = Get<WindowsPlatform>().Watcher.Watch(Path.GetDirectoryName(Get<WindowsPlatform>().Hosts.HostsPath)!, _ => hosts.OnHostsChanged());
        ui.Post(() => _ = hosts.CheckPendingRestoreAsync());
        _ = Get<CatalogViewModel>().ReloadAsync();

        // FR-55a: наблюдение за профилями выбранной цели (при «Любой версии» — всех установленных).
        var selector = Get<TargetSelectorViewModel>();
        var watcher = Get<ProfileWatchService>();
        void Watch() => watcher.WatchTargets(
            selector.Current is { Kind: TargetChoiceKind.Installed, Target: { } t } ? [t]
            : selector.Current is { Kind: TargetChoiceKind.AnyVersion } ? _targets : []);
        selector.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TargetSelectorViewModel.SelectedItem) && selector.Current is not null)
                Watch();
        };
        Watch();

        // FR-21a: щелчок по надписи каталога и F5 — сразу, без учёта срока свежести.
        Get<CatalogStatusViewModel>().RefreshRequested = () => _ = CrawlAsync(force: true);
    }

    /// <summary>
    /// 0.4.17 (FR-82): новый слой окна на текущем языке. Процесс, база и фоновые операции не трогаются — построение каталога
    /// продолжается. После показа окна — <see cref="CompleteLanguage"/>, при сбое — <see cref="CancelLanguage"/>.
    /// </summary>
    public MainWindowViewModel BeginLanguage()
    {
        var old = _ui;
        _ui = BuildUi();
        try
        {
            var vm = Get<MainWindowViewModel>();
            _previousUi = old;
            return vm;
        }
        catch
        {
            _ui = old;
            throw;
        }
    }

    public void CompleteLanguage()
    {
        if (_previousUi is { } old)
        {
            _previousUi = null;
            old.GetRequiredService<ProfileWatchService>().Dispose();
            old.GetRequiredService<MainWindowViewModel>().Detach();
            old.GetRequiredService<RhinoNotes>().Stop();
        }

        Get<BackgroundOperations>().RefreshTitles();
        StartUi();
        Get<IAppLog>().Info($"Язык: {System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}.");
    }

    public void CancelLanguage()
    {
        if (_previousUi is { } old)
            _ui = old;
        _previousUi = null;
    }

    // FR-20, FR-21: фоновое построение кэша; каталог работает и до его окончания.
    private async Task CrawlAsync(bool force)
    {
        if (Interlocked.Exchange(ref _crawling, 1) == 1)
            return; // уже идёт
        try
        {
            await CrawlOnceAsync(force);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Get<IAppLog>().Error($"Обновление каталога: {e.Message}", e);
        }
        finally
        {
            Volatile.Write(ref _crawling, 0);
            Get<IUiDispatcher>().Post(() =>
            {
                if (IsStopping)
                    return;
                var status = Get<CatalogStatusViewModel>();
                if (status.IsBusy)
                    ShowCatalogState(offline: true);
                status.IsBusy = false;
            });
        }
    }

    private Task CrawlOnceAsync(bool force) => Get<BackgroundOperations>().RunAsync(() => Strings.Op_Crawl, async ctx =>
    {
        var ui = Get<IUiDispatcher>();
        var lastReload = 0;
        var progress = new ImmediateProgress<CrawlProgress>(p =>
        {
            // Каталог доступен во время построения кэша (FR-21): список перечитывается каждые 300 пакетов.
            if (p.Done - Volatile.Read(ref lastReload) >= 300)
            {
                Volatile.Write(ref lastReload, p.Done);
                _ = Get<CatalogViewModel>().ReloadAsync();
            }

            ctx.Report(p.Total == 0 ? 1 : (double)p.Done / p.Total,
                () => p.Throttled ? Strings.Op_CrawlThrottled : string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Op_CrawlDetail, p.Done, p.Total, p.Concurrency));
            ui.Post(() => Get<CatalogStatusViewModel>().ShowProgress(p));
        });
        var result = await Get<CatalogCrawler>().RunAsync(progress, ctx.Token, forceIndex: force);

        // Индекс получен с сервера — иконки пакетов, которых там больше нет, удаляются из кэша icons.
        if (!result.IndexOffline && result.IndexPackages > 0)
        {
            var names = Get<CatalogService>().LoadSnapshot().Packages.Select(p => p.Name).ToList();
            if (names.Count == result.IndexPackages)
                _ = PruneIconsAsync(names);
        }

        ui.Post(() =>
        {
            if (IsStopping)
                return;
            RebuildTargetList();
            ShowCatalogState(result.IndexOffline);
            _ = Get<CatalogViewModel>().ReloadAsync();
        });
    }, blocksLanguage: false);

    /// <summary>
    /// FR-34e: чистка кэша иконок. Иконки установленных плагинов (manual / local package) не трогаются, поэтому чистка ждёт
    /// первого скана «Установленных»; скана не было — в этом запуске не чистится.
    /// </summary>
    private async Task PruneIconsAsync(IReadOnlyList<string> serverNames)
    {
        try
        {
            await Get<InstalledNames>().First.WaitAsync(TimeSpan.FromMinutes(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return;
        }

        if (IsStopping)
            return;
        var installed = Get<InstalledNames>().All(_targets, Get<InstallRegistry>().All().Select(r => r.Name));
        Get<IconService>().PruneOrphans(serverNames.Concat(installed));
    }

    private void StartYakCheck(AppSettings settings, IAppLog log) => _ = Get<BackgroundOperations>().RunAsync(() => Strings.Op_CheckYak, async ctx =>
    {
        var ui = Get<IUiDispatcher>();
        var tools = await Get<YakToolLibrary>().RefreshAsync(_targets, ctx.Token);
        ui.Post(() => Get<SettingsViewModel>().RebuildYak());

        // FR-18: мастер первого запуска; FR-12: проверка новых сборок yak — не чаще раза в сутки.
        _ = Get<YakUiUpdatesViewModel>().StartupCheckAsync(); // NFR-01a: не чаще раза в сутки
        // FR-101c: установки «не проверено с сервером» — проверить размер, когда есть сеть.
        _ = Task.Run(async () =>
        {
            try
            {
                if (await Get<CustomPathService>().RecheckUnverifiedAsync() > 0)
                    ui.Post(() => Get<Rescanner>().Rescan());
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (!IsStopping)
                    log.Error($"Проверка «не проверено с сервером»: {e.Message}", e);
            }
        });
        if (!settings.FirstRunDone)
            ui.Post(() => _ = AppShell.ShowWizardAsync(new FirstRunViewModel(Get<IFirstRunBackend>())));
        else if (Get<YakService>().IsCheckDue)
            _ = Get<BackgroundOperations>().RunAsync(() => Strings.Op_YakCheck, async c2 =>
            {
                await Get<YakService>().CheckAsync(c2.Token);
                ui.Post(() => Get<SettingsViewModel>().RebuildYak());
            }, blocksLanguage: false);
        foreach (var tool in tools)
            log.Info($"yak {tool.Version?.ToString() ?? "?"} ({tool.Path}): привязка {tool.BoundRhinoMajor?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"}{(tool.Problem is null ? "" : "; не используется: " + tool.Problem)}");
    }, blocksLanguage: false);

    private void RebuildTargetList()
    {
        var settings = Get<AppSettings>();
        var releases = Get<CatalogService>().GetKnownRhinoReleases();

        // FR-81b: major-версии из тегов каталога пополняют список в настройках.
        var newMajors = TargetChoiceBuilder.NewMajors(settings.RhinoMajors!, releases, _targets.Select(t => t.Major));
        if (newMajors.Count > 0)
        {
            settings.RhinoMajors!.AddRange(newMajors);
            Get<SettingsStore>().Save(settings);
            Get<IAppLog>().Info($"Новые версии Rhino из каталога: {string.Join(", ", newMajors)}");
        }

        Get<TargetSelectorViewModel>().Rebuild(TargetChoiceBuilder.Build(_targets, settings.RhinoMajors!, releases));
    }

    private void ShowCatalogState(bool offline)
    {
        var catalog = Get<CatalogService>();
        var (packages, _, _) = catalog.GetCacheStats();
        if (catalog.IndexFetchedAt is { } fetched && packages > 0)
            Get<CatalogStatusViewModel>().ShowReady(packages, catalog.GetPendingPackages().Count(p => catalog.FailureOf(p.Name) is null), fetched, offline, DateTimeOffset.Now);
    }

    /// <summary>Имена установленных плагинов для чистки кэша иконок (FR-34e).</summary>
    internal sealed class InstalledNames
    {
        private readonly TaskCompletionSource _first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);

        public SemaphoreSlim ScanGate { get; } = new(1);

        /// <summary>Завершается после первого скана «Установленных» — ждать можно и после его конца.</summary>
        public Task First => _first.Task;

        public void Add(IEnumerable<string> names)
        {
            lock (_seen)
                _seen.UnionWith(names);
            _first.TrySetResult();
        }

        /// <summary>Из сканов, реестра установок и папок packages всех версий Rhino.</summary>
        public IReadOnlyList<string> All(IReadOnlyList<RhinoTarget> targets, IEnumerable<string> registry)
        {
            var folders = targets.SelectMany(t => new[] { t.UserPackagesDirectory, t.AllUsersPackagesDirectory }).Where(Directory.Exists)
                .SelectMany(d => Directory.EnumerateDirectories(d)).Select(d => Path.GetFileName(d));
            lock (_seen)
                return [.. _seen, .. registry, .. folders];
        }
    }

    /// <summary>Источник данных экрана «Каталог»: кэш, установленные версии по цели, приоритет краулера.</summary>
    private sealed class CatalogSource(IServiceProvider sp) : ICatalogSource
    {
        public CatalogSnapshot LoadSnapshot() => sp.GetRequiredService<CatalogService>().LoadSnapshot();

        public IReadOnlyDictionary<string, string> InstalledFor(TargetChoice? choice) =>
            sp.GetRequiredService<InstalledVersions>().For(choice, sp.GetRequiredService<AppHost.TargetsHolder>().Targets);

        public FileCompat? Files => sp.GetRequiredService<FileCompat>();

        public void Prioritize(IEnumerable<string> names) => sp.GetRequiredService<CatalogCrawler>().Prioritize(names);
    }

    /// <summary>0.4.19 (FR-57f): самая новая версия Grasshopper 2 для цели — и пре-релиз (других пока нет).</summary>
    private static async Task InstallGrasshopper2Async(IServiceProvider sp, RhinoTarget target, CancellationToken ct)
    {
        var versions = (await sp.GetRequiredService<CatalogService>().GetVersionsAsync(Gh2Part.Package, ct).ConfigureAwait(false)).Value;
        var pick = versions.Select(v => (Info: v, File: CompatibilityRules.SelectBest(v.Distributions, d => d.Tag, target.Release),
                Number: YakUI.Core.Versioning.PackageVersion.TryParse(v.Version, out var n) ? n : null))
            .Where(x => x.File?.Url is not null && x.Number is not null).OrderByDescending(x => x.Number!).FirstOrDefault();
        if (pick.File is not { Url: { } url } file)
            throw new InstallFailedException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Gh2_NotAvailable, target.Major));
        var files = sp.GetRequiredService<InstallFiles>();
        var record = await files.GetAsync(new DownloadRequest(url, file.Filename ?? Path.GetFileName(new Uri(url).LocalPath), Gh2Part.Package, pick.Info.Version,
            file.Tag.Original, file.Size, pick.Info.CreatedAt), null, ct).ConfigureAwait(false);
        await sp.GetRequiredService<StandardInstaller>().InstallAsync(new InstallRequest(target, Gh2Part.Package, pick.Info.Version, record.Path, file.Tag, record.Sha256), ct).ConfigureAwait(false);
        files.Release(record);
    }

    /// <summary>Источник карточки пакета: версии из кэша, владельцы с сервера, инспекция .yak, ссылки.</summary>
    private sealed class PackageCardSource(IServiceProvider sp) : IPackageCardSource
    {
        public Task<CatalogResult<IReadOnlyList<PackageVersionInfo>>> GetVersionsAsync(string name, CancellationToken ct) =>
            sp.GetRequiredService<CatalogService>().GetVersionsAsync(name, ct);

        public (IReadOnlyList<PackageVersionInfo> Versions, bool IsFresh)? CachedVersions(string name) =>
            sp.GetRequiredService<CatalogService>().TryReadCached(name) is { } c ? (c.Result.Value, c.IsFresh) : null;

        public Task<IReadOnlyList<PackageVersionInfo>> FetchVersionsAsync(string name, CancellationToken ct) =>
            sp.GetRequiredService<CatalogService>().FetchVersionsNowAsync(name, ct);

        public async Task<PackageVersionInfo?> FetchVersionAsync(string name, string version, CancellationToken ct) =>
            await sp.GetRequiredService<CatalogService>().FetchVersionAsync(name, version, ct).ConfigureAwait(false);

        public Task<IReadOnlyList<PackageOwner>> GetOwnersAsync(string name, CancellationToken ct) =>
            sp.GetRequiredService<YakApiClient>().GetOwnersAsync(name, ct);

        public Task<YakInspection> InspectAsync(string url, string? filename, CancellationToken ct) =>
            sp.GetRequiredService<YakInspectionService>().InspectAsync(url, filename, ct);

        public bool OpenUrl(string? url) => sp.GetRequiredService<WindowsPlatform>().Urls.TryOpen(url);

        public void Download(DownloadRequest request) => sp.GetRequiredService<DownloadQueue>().Enqueue(request);

        public bool IsInspectionCached(string url) => sp.GetRequiredService<YakInspectionService>().GetCached(url) is not null;

        public bool AutoInspectArchive => sp.GetRequiredService<AppSettings>().AutoInspectArchive;

        public TargetRuntime RuntimeOf(RhinoRelease target) => sp.GetRequiredService<DotNetRuntimeTable>().Resolve(target);

        public FileVerdict? VerdictOf(string url, DistributionTag tag, RhinoRelease target) => sp.GetRequiredService<FileCompat>().Verdict(url, tag, target);

        public Task<FileVerdict?> CheckFileAsync(string url, string? filename, DistributionTag tag, RhinoRelease target, CancellationToken ct) =>
            sp.GetRequiredService<FileCompat>().CheckAsync(url, filename, tag, target, ct);

        public IReadOnlyList<string?> CheckedBuilds(string url) =>
            sp.GetRequiredService<YakInspectionService>().AssembliesOf(url)?.Where(a => PluginRuntime.IsMain(a.Path) && !a.IsGrasshopper2).Select(a => a.Runtime).Distinct().ToList() ?? [];

        private InstalledItem? ProfileItem(string name, RhinoRelease target) => sp.GetRequiredService<InstalledViewModel>().OverviewOf(target)?.Items
            .FirstOrDefault(i => i.Scope == InstalledScope.User && i.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        public RhinoNotes Notes => sp.GetRequiredService<RhinoNotes>();

        public Gh2State Grasshopper2Of(string name, RhinoRelease target) => ProfileItem(name, target)?.Grasshopper2 ?? Gh2State.None;

        public async Task<UninstallOutcome?> EnableGrasshopper2Async(string name, RhinoRelease target)
        {
            if (ProfileItem(name, target) is not { } item)
                return null;
            var outcome = await sp.GetRequiredService<PluginSwitches>().SetGrasshopper2Async(item, on: true);
            sp.GetRequiredService<Rescanner>().Rescan();
            return outcome;
        }

        public string? SameNameNote(string name, RhinoRelease target) =>
            sp.GetRequiredService<InstalledViewModel>().OverviewOf(target) is { } o ? SameName.Note(o, name) : null;

        public IReadOnlyList<string?> InstalledBuilds(string name, string version)
        {
            if (sp.GetRequiredService<TargetSelectorViewModel>().Current is not { Target: { } target })
                return [];
            var dir = Path.Combine(target.UserPackagesDirectory, name, version);
            try
            {
                return Directory.Exists(dir) ? PluginRuntime.Of(dir, Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) : [];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }

        public PackageContentKind? InstalledKind(string name, string version)
        {
            // FR-30b: папка установленной версии в выбранной версии Rhino — по расширениям файлов, без выполнения кода.
            if (sp.GetRequiredService<TargetSelectorViewModel>().Current is not { Target: { } target })
                return null;
            var dir = Path.Combine(target.UserPackagesDirectory, name, version);
            try
            {
                return Directory.Exists(dir) ? YakUI.Core.Archive.PackageContentKindDetector.Detect(dir) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        public Task<RemoteFileState> CheckRemoteAsync(string url, string? filename, CancellationToken ct) =>
            sp.GetRequiredService<RemoteFileChecker>().CheckAsync(url, filename, ct);

        public void RecordRemote(string url, RemoteFileState state, string? filename) =>
            sp.GetRequiredService<RemoteFileChecker>().Record(url, state, filename);

        public bool IsDownloaded(string url) => sp.GetRequiredService<Downloader>().FindExisting(url) is not null;

        public bool IsInstallableTarget(RhinoRelease? target) => FindTarget(target) is not null;

        private RhinoTarget? FindTarget(RhinoRelease? release) => release is { } r
            ? sp.GetRequiredService<TargetsHolder>().Targets.Where(t => t.Release == r).MaxBy(t => t.Version)
            : null;

        public bool IsPinned(string package, RhinoRelease? release) =>
            FindTarget(release) is { } t && sp.GetRequiredService<PinRegistry>().Find(StandardInstaller.TargetKey(t), package) is not null;

        public async Task<UninstallOutcome?> ChangeVersionAsync(string package, string? from, string version, RhinoRelease release) =>
            FindTarget(release) is { } t
                ? await sp.GetRequiredService<LifecycleCoordinator>().ChangeVersionAsync(t, package, from, version)
                : new UninstallOutcome(false, Strings.Card_InstallTargetHint);

        public async Task<UninstallOutcome?> TogglePinAsync(string package, string? version, RhinoRelease release)
        {
            if (FindTarget(release) is not { } t)
                return new UninstallOutcome(false, Strings.Card_InstallTargetHint);
            var lc = sp.GetRequiredService<LifecycleCoordinator>();
            return IsPinned(package, release) ? lc.Unpin(t, package) : await lc.PinAsync(t, package, version);
        }

        public async Task<UninstallOutcome?> UninstallAsync(string package, RhinoRelease release)
        {
            var target = FindTarget(release);
            return target is null
                ? new UninstallOutcome(false, Strings.Card_InstallTargetHint)
                : await sp.GetRequiredService<UninstallCoordinator>().UninstallAsync(target, package);
        }

        public async Task<UninstallOutcome?> InstallWithOptionsAsync(CardInstallRequest request)
        {
            if (FindTarget(request.Target) is not { } target)
                return new UninstallOutcome(false, Strings.Card_InstallTargetHint);
            var paths = sp.GetRequiredService<CustomPathService>();
            var choice = await paths.ChooseAsync(target, request.Package, request.Version, request.Distribution.Tag, standardAllowed: true,
                runtimeFolders: request.Frameworks);
            if (choice is null)
                return null;
            try
            {
                return choice.Mode == InstallMode.Standard
                    ? new UninstallOutcome(true, PackageCardViewModel.FormatInstall(await InstallAsync(request, CancellationToken.None)))
                    : await paths.InstallFromCatalogAsync(target, request, choice);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                return new UninstallOutcome(false, string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Card_InstallFailed, e.Message));
            }
        }

        public async Task<UninstallOutcome?> ReinstallAsync(CardInstallRequest request)
        {
            if (FindTarget(request.Target) is not { } target)
                return new UninstallOutcome(false, Strings.Card_InstallTargetHint);
            var text = string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Card_ReinstallConfirm, request.Package, request.Version, target.DisplayName);
            if (!await sp.GetRequiredService<IDialogService>().ConfirmAsync(Strings.Card_Reinstall, text, Strings.Card_Reinstall))
                return null;
            try
            {
                return new UninstallOutcome(true, PackageCardViewModel.FormatInstall(await InstallAsync(request, CancellationToken.None)));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                return new UninstallOutcome(false, string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Card_InstallFailed, e.Message));
            }
        }

        private async Task<bool> HasGrasshopper2Async(string package, PackageDistribution d, CancellationToken ct)
        {
            if (d.Url is null || package.Equals(Gh2Part.Package, StringComparison.OrdinalIgnoreCase))
                return false;
            try
            {
                return (await sp.GetRequiredService<YakInspectionService>().InspectAsync(d.Url, d.Filename, ct).ConfigureAwait(false)).Assemblies.Any(a => a.IsGrasshopper2);
            }
            catch (Exception e) when (e is not OutOfMemoryException && !ct.IsCancellationRequested)
            {
                sp.GetRequiredService<IAppLog>().Info($"{package}: частичное чтение перед установкой не удалось ({e.Message}) — проверка по скачанному файлу.");
                return false;
            }
        }

        public async Task<InstallResult> InstallAsync(CardInstallRequest request, CancellationToken ct)
        {
            using var quiet = sp.GetRequiredService<ProfileWatchService>().Suppress();
            var target = FindTarget(request.Target) ?? throw new InstallFailedException(Strings.Card_InstallTargetHint);
            var d = request.Distribution;
            InstallResult? result = null;
            Exception? error = null;
            await sp.GetRequiredService<BackgroundOperations>().RunAsync(
                string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Card_Installing, request.Package, request.Version),
                async ctx =>
                {
                    // FR-84a: ход — полосой в строке пакета и в карточке; «Отмена» — пока идёт скачивание.
                    using var scope = sp.GetRequiredService<InstallProgressTracker>().Begin(request.Package, ctx.Token);
                    try
                    {
                        var switches = sp.GetRequiredService<PluginSwitches>();
                        // FR-57f, п. 7: часть для Grasshopper 2 — до скачивания, частичным чтением .yak; не вышло — по скачанному файлу.
                        Gh2Action? gh2 = null;
                        if (await HasGrasshopper2Async(request.Package, d, ctx.Token).ConfigureAwait(false))
                            gh2 = await switches.AskGrasshopper2Async(target, request.Package).ConfigureAwait(false)
                                  ?? throw new InstallFailedException(Strings.Conf_Cancelled);
                        // Файл — из папки загрузок пользователя или во временную папку установки (FR-37c);
                        // удалённый с сервера — только из загрузок (FR-37a).
                        var files = sp.GetRequiredService<InstallFiles>();
                        var record = await files.GetAsync(
                                new DownloadRequest(d.Url ?? throw new InstallFailedException(Strings.Err_NoDistributionUrl),
                                    d.Filename ?? Path.GetFileName(new Uri(d.Url).LocalPath), request.Package, request.Version, d.Tag.Original, d.Size, request.PublishedAt),
                                new ImmediateProgress<DownloadProgress>(p =>
                                {
                                    ctx.Report(p.Total is > 0 ? (double)p.Done / p.Total.Value : null);
                                    if (p.Verifying)
                                        scope.Verifying();
                                    else
                                        scope.Downloading(p.Done, p.Total);
                                }),
                                scope.DownloadToken).ConfigureAwait(false);
                        ctx.Report(null, record.Filename);
                        // 0.4.19: те же компоненты у ручного плагина; часть для Grasshopper 2 («Переустановить» — без вопросов о конфликте).
                        var decision = await switches.AskAsync(target, request.Package, record.Path, ctx.Token, gh2).ConfigureAwait(false)
                                       ?? throw new InstallFailedException(Strings.Conf_Cancelled);
                        scope.Installing();
                        result = await sp.GetRequiredService<StandardInstaller>().InstallAsync(
                            new InstallRequest(target, request.Package, request.Version, record.Path, d.Tag, record.Sha256, ForceBuiltIn: request.Reinstall), ctx.Token).ConfigureAwait(false);
                        files.Release(record); // временный файл — сразу после успеха
                        result = result with { Warnings = [.. result.Warnings, .. switches.Apply(target, decision, result)] };
                        scope.Succeeded();
                    }
                    catch (Exception e)
                    {
                        scope.Failed(e is OperationCanceledException ? "" : e.Message);
                        error = e;
                        throw;
                    }
                }).ConfigureAwait(false);

            if (error is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
            if (result is null)
                throw new OperationCanceledException();

            sp.GetRequiredService<Rescanner>().Rescan();
            return result;
        }
    }

    /// <summary>Пересканирование по FR-55a: «Установленные» (вместе со сверкой реестра) и метки каталога.</summary>
    internal sealed class Rescanner(IServiceProvider sp)
    {
        public void Rescan() => Rescan("установка / удаление / перенос", force: true);

        public void Rescan(string reason, bool force) => sp.GetRequiredService<IUiDispatcher>().Post(() =>
        {
            sp.GetRequiredService<InstalledViewModel>().Refresh(reason, force);
            _ = sp.GetRequiredService<CatalogViewModel>().ReloadAsync();
        });
    }

    /// <summary>Удаление фоновой операцией; наблюдатель на это время приглушён, затем — пересканирование.</summary>
    private sealed class UninstallBackend(IServiceProvider sp) : IUninstallBackend
    {
        public UninstallPreview Preview(RhinoTarget target, string name) => sp.GetRequiredService<StandardUninstaller>().Preview(target, name);

        public async Task<UninstallResult> UninstallAsync(RhinoTarget target, string name)
        {
            UninstallResult? result = null;
            Exception? error = null;
            using (sp.GetRequiredService<ProfileWatchService>().Suppress())
            {
                await sp.GetRequiredService<BackgroundOperations>().RunAsync(
                    string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Un_Removing, name, target.DisplayName),
                    async ctx =>
                    {
                        try
                        {
                            result = await sp.GetRequiredService<StandardUninstaller>().UninstallAsync(target, name, ctx.Token).ConfigureAwait(false);
                        }
                        catch (Exception e)
                        {
                            error = e;
                            throw;
                        }
                    }, cancellable: false).ConfigureAwait(false);
            }

            sp.GetRequiredService<Rescanner>().Rescan();
            if (error is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
            return result ?? throw new OperationCanceledException();
        }
    }

    /// <summary>Версии из кэша каталога, файлы — из папки загрузок или скачанные (этап 4).</summary>
    private sealed class PackageFiles(IServiceProvider sp) : IPackageFiles
    {
        public async Task<IReadOnlyList<PackageVersionInfo>> GetVersionsAsync(string name, CancellationToken ct) =>
            (await sp.GetRequiredService<CatalogService>().GetVersionsAsync(name, ct).ConfigureAwait(false)).Value;

        public Task<DownloadRecord> GetFileAsync(DownloadRequest request, CancellationToken ct) => GetFileAsync(request, null, ct);

        public Task<DownloadRecord> GetFileAsync(DownloadRequest request, IProgress<DownloadProgress>? progress, CancellationToken ct) =>
            sp.GetRequiredService<InstallFiles>().GetAsync(request, progress, ct);

        public void Release(DownloadRecord file) => sp.GetRequiredService<InstallFiles>().Release(file);
    }

    /// <summary>Обновление, откат, «Обновить всё» — фоновыми операциями; наблюдатель приглушён, затем пересканирование.</summary>
    private sealed class LifecycleBackend(IServiceProvider sp) : ILifecycleBackend
    {
        public IReadOnlyDictionary<string, PinRecord> Pins(RhinoTarget target) =>
            sp.GetRequiredService<PinRegistry>().ForTarget(StandardInstaller.TargetKey(target));

        public AutoUpdateState AutoUpdate(RhinoTarget target) => sp.GetRequiredService<RhinoAutoUpdateReader>().Read(target.Major);

        public Task<VersionChangeResult> ChangeVersionAsync(RhinoTarget target, string name, string? version) =>
            Run(string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Lc_Changing, name, version ?? "…"),
                ct => sp.GetRequiredService<PackageLifecycle>().ChangeVersionAsync(target, name, version, null, ct), cancellable: false);

        public Task<IReadOnlyList<BulkItemResult>> UpdateAllAsync(RhinoTarget target, IReadOnlyCollection<string>? only) =>
            Run(string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Lc_Updating, target.DisplayName),
                ct => sp.GetRequiredService<PackageLifecycle>().UpdateAllAsync(target, only, null, ct), cancellable: true);

        public void Pin(RhinoTarget target, string name)
        {
            sp.GetRequiredService<PackageLifecycle>().Pin(target, name);
            sp.GetRequiredService<Rescanner>().Rescan();
        }

        public void Unpin(RhinoTarget target, string name)
        {
            sp.GetRequiredService<PackageLifecycle>().Unpin(target, name);
            sp.GetRequiredService<Rescanner>().Rescan();
        }

        private async Task<T> Run<T>(string title, Func<CancellationToken, Task<T>> work, bool cancellable)
        {
            T? result = default;
            Exception? error = null;
            using (sp.GetRequiredService<ProfileWatchService>().Suppress())
            {
                await sp.GetRequiredService<BackgroundOperations>().RunAsync(title, async ctx =>
                {
                    try
                    {
                        result = await work(ctx.Token).ConfigureAwait(false);
                    }
                    catch (Exception e)
                    {
                        error = e;
                        throw;
                    }
                }, cancellable).ConfigureAwait(false);
            }

            sp.GetRequiredService<Rescanner>().Rescan();
            if (error is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
            return result ?? throw new OperationCanceledException();
        }
    }

    /// <summary>Источник экрана «Журнал» (FR-90).</summary>
    private sealed class JournalSource(IServiceProvider sp) : IJournalSource
    {
        public IReadOnlyList<JournalEntry> ReadLatest(int count) => sp.GetRequiredService<OperationJournal>().ReadLatest(count);

        public string LogsDirectory => Path.Combine(sp.GetRequiredService<WindowsPlatform>().Paths.DataDirectory, "logs");

        public bool OpenFolder(string path) => sp.GetRequiredService<WindowsPlatform>().Folders.Open(path);
    }

    /// <summary>«Настройки» (FR-83, FR-35, FR-13): сохранение в settings.json, применение без перезапуска.</summary>
    private sealed class SettingsBackend(IServiceProvider sp) : ISettingsBackend
    {
        public AppSettings Settings => sp.GetRequiredService<AppSettings>();

        public string? YakInternetProblem => sp.GetRequiredService<ThirdPartyPackageInstaller>().YakInternetProblem;

        public void Save() => sp.GetRequiredService<SettingsStore>().Save(Settings);

        public AppEnvironment? Environment => sp.GetRequiredService<AppEnvironment>();

        public string EnvironmentReport()
        {
            var platform = sp.GetRequiredService<WindowsPlatform>();
            var library = sp.GetRequiredService<YakToolLibrary>();
            return YakUI.Core.Diagnostics.EnvironmentReport.BuildFull(sp.GetRequiredService<TargetsHolder>().Targets, library.Tools, library.SelectFor,
                platform.Paths, sp.GetRequiredService<AppSettings>(), new YakUI.Core.Targets.RhinoAutoUpdateReader(platform.FileSystem, platform.Paths), DateTimeOffset.Now);
        }

        public Task<string?> SaveTextFileAsync(string title, string suggestedName, string text) => AppShell.SaveTextFileAsync(title, suggestedName, text);

        public Task CopyToClipboardAsync(string text) => AppShell.CopyToClipboardAsync(text);

        public long DownloadsFolderSize() => InstallFiles.FolderSize(Settings.ResolveDownloadsDirectory(sp.GetRequiredService<IPlatformPaths>().DataDirectory));

        public long InstallCacheSize() => InstallFiles.FolderSize(sp.GetRequiredService<InstallFiles>().CacheDirectory);

        public int CleanDownloads() => sp.GetRequiredService<InstallFiles>().CleanAll(
            new DownloadRegistry(sp.GetRequiredService<YakUiDatabase>()), sp.GetRequiredService<OperationJournal>());

        public IReadOnlyList<RhinoTarget> Targets => sp.GetRequiredService<TargetsHolder>().Targets;

        public IReadOnlyList<YakUI.Core.Tools.YakTool> Tools => sp.GetRequiredService<YakToolLibrary>().Tools;

        public YakUI.Core.Tools.YakTool? SelectFor(int rhinoMajor) => sp.GetRequiredService<YakToolLibrary>().SelectFor(rhinoMajor);

        public string? DeleteDownloadedYak(YakTool tool)
        {
            if (sp.GetRequiredService<BackgroundOperations>().RunningCount > 0)
                return Strings.Why_Busy; // FR-19: не во время операций
            try
            {
                sp.GetRequiredService<YakDownloadRegistry>().DeleteDownloaded(sp.GetRequiredService<IPlatformPaths>().YakToolsDirectory(), tool.Path,
                    sp.GetRequiredService<OperationJournal>());
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                return e.Message;
            }
        }

        public Task RefreshYakAsync() => sp.GetRequiredService<BackgroundOperations>().RunAsync(Strings.Op_CheckYak, async ctx =>
        {
            var tools = await sp.GetRequiredService<YakToolLibrary>().RefreshAsync(Targets, ctx.Token).ConfigureAwait(false);
            foreach (var tool in tools)
                sp.GetRequiredService<IAppLog>().Info($"yak {tool.Version?.ToString() ?? "?"} ({tool.Path}): привязка {tool.BoundRhinoMajor?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"}{(tool.Problem is null ? "" : "; не используется: " + tool.Problem)}");
        }, blocksLanguage: false);

        public void ApplyTheme(AppTheme theme) => AppShell.ApplyTheme(theme);

        public string DefaultDownloadsDirectory => Path.Combine(sp.GetRequiredService<WindowsPlatform>().Paths.DataDirectory, "downloads");

        public string? ApplyDownloadsDirectory(string path)
        {
            if (sp.GetRequiredService<DownloadQueue>().Items.Any(i => !i.IsFinished))
                return Strings.Set_DownloadsBusy;
            try
            {
                var full = Path.GetFullPath(path);
                Directory.CreateDirectory(full);
                var probe = Path.Combine(full, ".yakui-write-test-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "");
                File.Delete(probe);
                sp.GetRequiredService<Downloader>().Directory = full;
                sp.GetRequiredService<IconService>().DownloadsDirectory = full;
                sp.GetRequiredService<OperationJournal>().Write("settings", "downloads-directory", "changed", details: new { path = full });
                sp.GetRequiredService<IUiDispatcher>().Post(() => sp.GetRequiredService<DownloadsViewModel>().Reload());
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return e.Message;
            }
        }

        public Task<string?> PickFolderAsync(string title) => AppShell.PickFolderAsync(title);

        public YakCheckResult? LastYakCheck => sp.GetRequiredService<YakService>().LastCheck;

        public async Task<YakCheckResult> CheckYakUpdatesAsync()
        {
            YakCheckResult? result = null;
            await sp.GetRequiredService<BackgroundOperations>().RunAsync(Strings.Op_YakCheck,
                async ctx => result = await sp.GetRequiredService<YakService>().CheckAsync(ctx.Token).ConfigureAwait(false), blocksLanguage: false).ConfigureAwait(false);
            return result ?? throw new InvalidOperationException(Strings.Set_YakCheck);
        }

        public Task<string> DownloadYakAsync(string version) => DownloadYak(sp, version);

        public string? CheckWritable(string path)
        {
            try
            {
                Directory.CreateDirectory(path);
                var probe = Path.Combine(path, ".yakui-write-test-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return e.Message;
            }
        }

        public void OpenFirstRunWizard() => _ = AppShell.ShowWizardAsync(new FirstRunViewModel(sp.GetRequiredService<IFirstRunBackend>()));

        public Task<string?> PickYakAsync(string title) => AppShell.PickFileAsync(title, "yak.exe", "*.exe");

        public bool OpenFolder(string path) => sp.GetRequiredService<WindowsPlatform>().Folders.Open(path);
    }

    /// <summary>Скачивание yak фоновой операцией; переключение — когда других операций нет (FR-19).</summary>
    private static async Task<string> DownloadYak(IServiceProvider sp, string version)
    {
        string? message = null;
        Exception? error = null;
        var ops = sp.GetRequiredService<BackgroundOperations>();
        await ops.RunAsync(string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Op_YakDownload, version), async ctx =>
        {
            try
            {
                message = await sp.GetRequiredService<YakService>().DownloadAsync(version, () => ops.RunningCount > 1, ctx.Token).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                error = e;
                throw;
            }
        }).ConfigureAwait(false);
        if (error is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
        sp.GetRequiredService<IUiDispatcher>().Post(() => sp.GetRequiredService<SettingsViewModel>().RebuildYak());
        return message ?? "";
    }

    /// <summary>Мастер первого запуска (FR-18).</summary>
    private sealed class FirstRunBackend(IServiceProvider sp) : IFirstRunBackend
    {
        public IReadOnlyList<RhinoTarget> Targets => sp.GetRequiredService<TargetsHolder>().Targets;

        public IReadOnlyList<YakTool> Tools => sp.GetRequiredService<YakToolLibrary>().Tools;

        public YakTool? SelectFor(int rhinoMajor) => sp.GetRequiredService<YakToolLibrary>().SelectFor(rhinoMajor);

        public YakCheckResult? LastCheck => sp.GetRequiredService<YakService>().LastCheck;

        public Task<YakCheckResult> CheckAsync() => sp.GetRequiredService<ISettingsBackend>().CheckYakUpdatesAsync();

        public Task<string> DownloadAsync(string version) => DownloadYak(sp, version);

        public void MarkDone()
        {
            var settings = sp.GetRequiredService<AppSettings>();
            settings.FirstRunDone = true;
            sp.GetRequiredService<SettingsStore>().Save(settings);
        }
    }

    /// <summary>Источник экрана «Загрузки». Удаляется только файл в папке загрузок и его запись в реестре.</summary>
    private sealed class DownloadsSource(IServiceProvider sp) : IDownloadsSource
    {
        public DownloadQueue Queue => sp.GetRequiredService<DownloadQueue>();

        public string Directory => sp.GetRequiredService<Downloader>().Directory;

        public IReadOnlyList<DownloadRecord> Library() => new DownloadRegistry(sp.GetRequiredService<YakUiDatabase>()).All();

        public DateTimeOffset? PublishedAt(DownloadRecord record) =>
            record.PublishedAt
            ?? (record.Package is { } name && sp.GetRequiredService<CatalogViewModel>().Snapshot.ByName.TryGetValue(name, out var p)
                ? p.Versions.FirstOrDefault(v => v.Text == record.Version)?.CreatedAt
                : null);

        public void Forget(DownloadRecord record)
        {
            var root = Path.GetFullPath(Directory).TrimEnd('\\') + "\\";
            var file = Path.GetFullPath(record.Path);
            if (file.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(file))
                File.Delete(file);
            new DownloadRegistry(sp.GetRequiredService<YakUiDatabase>()).Remove(record.Id);
            sp.GetRequiredService<OperationJournal>().Write("download", record.Filename, "deleted", details: new { record.Path, record.Sha256 });
        }

        public bool OpenFolder(string path) => sp.GetRequiredService<WindowsPlatform>().Folders.Open(path);

        public bool Reveal(string file) => sp.GetRequiredService<WindowsPlatform>().Folders.Reveal(file);
    }

    /// <summary>Источник экрана «Установленные».</summary>
    private sealed class InstalledSource(IServiceProvider sp) : IInstalledSource
    {
        public IReadOnlyList<RhinoTarget> Targets => sp.GetRequiredService<TargetsHolder>().Targets;

        public string Stamp(RhinoTarget target) => FolderStamp.Of([
            target.UserPackagesDirectory, target.GrasshopperLibrariesDirectory,
            CustomInstaller.UserObjectsDirectory(target), PythonModules.ScriptsDirectory(target)]);

        public void Note(string message) => sp.GetRequiredService<IAppLog>().Info(message);

        public Task<int> PickAsync(string title, string message, IReadOnlyList<string> items, string confirmText) =>
            sp.GetRequiredService<IDialogService>().PickAsync(title, message, items, confirmText);

        public void BindGroup(string groupKey, string pluginKey)
        {
            sp.GetRequiredService<ManualBindingStore>().Bind(groupKey, pluginKey);
            sp.GetRequiredService<IAppLog>().Info($"Ручная привязка объектов: {groupKey} → {pluginKey}.");
        }

        public void UnbindGroup(string groupKey)
        {
            sp.GetRequiredService<ManualBindingStore>().Unbind(groupKey);
            sp.GetRequiredService<IAppLog>().Info($"Ручная привязка объектов: {groupKey} отвязано.");
        }

        public async Task<string?> RemovePythonLeftoversAsync(IReadOnlyList<string> modules)
        {
            if (modules.Count == 0)
                return null;
            var owned = sp.GetRequiredService<InstallRegistry>().All().SelectMany(r => r.Links).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var left = PythonModules.Leftovers(Targets, modules, owned);
            if (left.Count == 0)
                return null;
            var text = Strings.Py_LeftoversConfirm + Environment.NewLine + string.Join(Environment.NewLine, left.Select(f => "• " + f));
            if (!await sp.GetRequiredService<IDialogService>().ConfirmAsync(Strings.Un_Title, text, Strings.Loose_Button))
                return null;
            var bin = sp.GetRequiredService<YakUI.Platform.Windows.WindowsPlatform>().RecycleBin;
            var log = sp.GetRequiredService<IAppLog>();
            var removed = new List<string>();
            foreach (var f in left)
            {
                try
                {
                    bin.Recycle(f);
                    removed.Add(f);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
                {
                    log.Error($"Python-модуль {f}: {e.Message}", e);
                }
            }

            log.Info($"FR-57d: Python-модули удалённого плагина — в Корзину: {string.Join(", ", removed)}.");
            return string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Py_LeftoversRemoved, string.Join(", ", removed));
        }

        public async Task<InstalledOverview> GetAsync(RhinoTarget target, CancellationToken ct)
        {
            // 0.4.17: один скан за раз — отменённый (смена языка, другой Rhino) сначала заканчивается.
            var gate = sp.GetRequiredService<InstalledNames>().ScanGate;
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                FileParseCache.Cancellation = ct;
                return await ScanAsync(target, ct).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        }

        private async Task<InstalledOverview> ScanAsync(RhinoTarget target, CancellationToken ct)
        {
            // FR-49: отложенные удаления прежних версий — когда Rhino закрыт (сканирование идёт и по FR-55a).
            foreach (var removed in sp.GetRequiredService<PendingRemovals>().Process())
                sp.GetRequiredService<IAppLog>().Info($"Отложенное удаление выполнено: {removed}");

            // 0.4.12: замеры частей сканирования — в журнал.
            var sw = System.Diagnostics.Stopwatch.StartNew();
            long Lap()
            {
                ct.ThrowIfCancellationRequested();
                var ms = sw.ElapsedMilliseconds;
                sw.Restart();
                return ms;
            }

            FileParseCache.ResetStats();
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            var overview = sp.GetRequiredService<InstalledOverviewService>().GetFolders(target);
            sp.GetRequiredService<PluginSwitches>().RepeatGrasshopper2(target, overview.Items); // FR-57f: после обновления пакета
            _ = sp.GetRequiredService<PluginSwitches>().OfferReplaceAsync(target, overview.Items); // окно сканирование не ждёт
            var tPackages = Lap();

            // Этап 3: установки по пользовательскому пути из реестра (FR-46); FR-47 — двойная установка.
            var key = StandardInstaller.TargetKey(target);
            var registryAll = sp.GetRequiredService<InstallRegistry>().All();

            // FR-55a: пакеты профиля, поставленные из стороннего файла (собран из архива, импорт .yak, «не проверено с сервером»);
            // группа — по факту (FR-55b, InstalledViewModel).
            var thirdParty = registryAll.Where(r => r.Mode == InstallMode.Standard && r.TargetKey == key && r.Source != InstallSource.Catalog).ToList();
            if (thirdParty.Count > 0)
            {
                overview = overview with
                {
                    Items = overview.Items.Select(i => i.Scope == InstalledScope.User && i.ActiveVersion is { } v
                                                        && thirdParty.FirstOrDefault(r => r.Name.Equals(i.Name, StringComparison.OrdinalIgnoreCase) && BuiltInInstaller.SameVersion(r.Version, v)) is { } rec
                        ? i with { ThirdPartyRecord = rec }
                        : i).ToList(),
                };
            }

            // Libraries и своя папка — для всех версий Rhino (общие Libraries и .ghlink, FR-55a); «только распаковать» — своей версии.
            var custom = registryAll.Where(r => r.Mode != InstallMode.Standard
                                                && (r.TargetKey == key || r.Mode is InstallMode.GhLibraries or InstallMode.Custom)).ToList();
            if (custom.Count > 0)
            {
                var customNames = custom.Where(r => r.Mode == InstallMode.Custom).Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var standardNames = overview.Items.Where(i => i.Scope == InstalledScope.User).Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var items = overview.Items.Select(i => i.Scope == InstalledScope.User && customNames.Contains(i.Name) ? i with { IsDuplicate = true } : i)
                    .Concat(custom.Select(r => InstalledItem.FromCustom(target, r) with { IsDuplicate = r.Mode == InstallMode.Custom && standardNames.Contains(r.Name) }))
                    .ToList();
                overview = overview with { Items = items };
            }

            // FR-57: плагины в Libraries / по .ghlink / в UserObjects, не записанные в реестре YakUI, — в «Сторонних», все версии Rhino.
            var known = registryAll.Where(r => r.Mode is InstallMode.GhLibraries or InstallMode.Custom)
                .SelectMany(r => r.Links.Append(r.Path)).ToList();
            var userObjects = Path.Combine(Path.GetDirectoryName(target.GrasshopperLibrariesDirectory.TrimEnd('\\'))!, "UserObjects");
            var settingsFolders = GrasshopperSettings.ReadAssemblyFolders(
                Path.Combine(Path.GetDirectoryName(target.GrasshopperLibrariesDirectory.TrimEnd('\\'))!, GrasshopperSettings.FileName)); // только чтение
            var tRegistry = Lap();
            var rir = RirJournal.Read(RirJournal.DefaultPath(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)));
            var tRir = Lap();
            var scanned = GhLooseScanner.Scan(target.GrasshopperLibrariesDirectory, userObjects, known, DateTime.Today,
                sp.GetRequiredService<WindowsPlatform>().FileSystem.GetFileVersion, settingsFolders, rir);
            var tScan = Lap();
            // FR-57c: привязка .ghuser к плагинам (ручная, GUID, папка, вкладка) и имена строк. 0.4.16: кандидаты — и установки
            // YakUI в Libraries / своей папке (DecodingSpaces: объекты в «UserObjects\Decoding Spaces», а не там, куда их положил YakUI).
            var hosts = custom.Where(r => r.Mode is InstallMode.GhLibraries or InstallMode.Custom && Directory.Exists(r.Path))
                .Select(r => new LoosePlugin(r.Name, r.Version, PluginVersionSource.Grasshopper, LooseKind.Libraries, r.Path,
                    Directory.EnumerateFiles(r.Path, "*.gha", SearchOption.AllDirectories).ToList()) { IsHost = true, HostKey = Path.GetFileName(r.Path.TrimEnd('\\')) })
                .ToList();
            var manual = sp.GetRequiredService<ManualBindingStore>().Current(userObjects);
            var bindAll = LooseBinding.Bind([.. scanned, .. hosts], manual: manual);
            var loose = bindAll.Where(l => !l.IsHost).ToList();
            var hostGroups = bindAll.Where(l => l.IsHost && l.Groups.Count > 0).ToDictionary(l => l.Location, l => l.Groups, StringComparer.OrdinalIgnoreCase);
            if (hostGroups.Count > 0)
                overview = overview with
                {
                    Items = overview.Items.Select(i => i.CustomRecord is { } rec && hostGroups.TryGetValue(rec.Path, out var g) ? i with { BoundGroups = g } : i).ToList(),
                };
            var tBind = Lap();
            // FR-55c: теги места — только для этой версии Rhino (её packages и manual-строки).
            var catalog = sp.GetRequiredService<CatalogService>().LoadSnapshot();
            var profile = overview.Items.Where(i => i.Scope == InstalledScope.User).Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // FR-57b: журнал RIR_PluginManager — только чтение; живой процесс — тот же PID, то же время запуска, этот компьютер.
            var probe = sp.GetRequiredService<WindowsPlatform>().RhinoProcesses;
            bool Alive(RirEntry e) =>
                (e.Computer is null || string.Equals(e.Computer, Environment.MachineName, StringComparison.OrdinalIgnoreCase)) && probe.IsAlive(e.Pid, e.ProcessStart);
            long tTwice = 0, tPython = 0;
            static T Timed<T>(Func<T> f, out long ms)
            {
                var w = System.Diagnostics.Stopwatch.StartNew();
                var r = f();
                ms = w.ElapsedMilliseconds;
                return r;
            }

            overview = overview with
            {
                // FR-57d: модули Python плагинов в scripts и недостающие модули.
                Items = InstalledItem.MarkBlocked(InstalledItem.MarkSwitches(InstalledItem.MarkRuntime(Timed(() => PythonImports.Mark(InstalledItem.MarkRir(
                    InstallPlaces.Tag(
                        Timed(() => InstalledItem.MarkLoadsTwice([.. overview.Items, .. loose.Select(l => InstalledItem.FromLoose(target, l))]), out tTwice),
                        target.Major, profile, name => catalog.ByName.ContainsKey(name)),
                    rir, Alive), target), out tPython)), Targets.Select(t => t.Major), sp.GetRequiredService<AppSettings>().GhKnownMajors), sp.GetRequiredService<WindowsPlatform>().MarkOfTheWeb), // FR-101d
                // FR-57b: Revit без Rhino (или не читаемый) — только предупреждение.
                HostWarning = overview.Running.Any(r => r.IsInsideHost) || probe.FindRevit().Count == 0 ? null : Strings.Rir_RevitRunning,
            };

            FileParseCache.Flush();
            var (hits, misses) = FileParseCache.Stats;
            sp.GetRequiredService<IAppLog>().Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"Установленные · {target.DisplayName}: packages {tPackages} мс, реестр {tRegistry} мс, журнал RIR {tRir} мс, Libraries/UserObjects {tScan} мс, привязка .ghuser (GUID/папка/вкладка) {tBind} мс, «загружается дважды» {tTwice} мс, места/RIR/Python-импорты и scripts {tPython - tTwice} мс; разбор файлов: из кэша {hits}, заново {misses}."));

            // FR-55a: записи реестра, чьих папок больше нет (кто бы ни удалил пакет), снимаются.
            foreach (var r in sp.GetRequiredService<InstallRegistry>().RemoveStale(Directory.Exists))
            {
                sp.GetRequiredService<OperationJournal>().Write("install-registry", $"{r.Name} {r.Version}", "stale-removed", details: new { r.TargetKey, r.Path, r.Method });
                sp.GetRequiredService<IAppLog>().Info($"Реестр установок: снята устаревшая запись {r.Name} {r.Version} ({r.Path}).");
            }

            // FR-34e: иконки этих плагинов чистка кэша не трогает.
            sp.GetRequiredService<InstalledNames>().Add(overview.Items.Select(i => i.Name));
            return overview;
        }

        /// <summary>0.4.17: <c>yak list</c> подмешивается в уже показанный список; не дольше 15 с.</summary>
        public async Task<InstalledOverview> MergeYakAsync(InstalledOverview overview, CancellationToken ct)
        {
            var target = overview.Target;
            var log = sp.GetRequiredService<IAppLog>();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            // FirstRefresh — задача: её можно ждать и до, и после конца поиска yak.
            try
            {
                await sp.GetRequiredService<YakToolLibrary>().FirstRefresh.WaitAsync(TimeSpan.FromMinutes(1), ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                log.Warning("Установленные: поиск yak не закончился за минуту — список без сверки с yak list.");
            }

            var waited = sw.ElapsedMilliseconds;
            var merged = await sp.GetRequiredService<InstalledOverviewService>().MergeYakAsync(overview, TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
            log.Info($"Установленные · {target.DisplayName}: ожидание поиска yak {waited} мс, yak list {sw.ElapsedMilliseconds - waited} мс{(merged.YakListProblem is { } p ? ": " + p : "")}.");
            return merged;
        }

        public CatalogSnapshot Snapshot => sp.GetRequiredService<CatalogService>().LoadSnapshot();

        public FileCompat? Files => sp.GetRequiredService<FileCompat>();

        public async Task<bool> CheckUpdatesAsync(InstalledOverview overview, CancellationToken ct)
        {
            var files = sp.GetRequiredService<FileCompat>();
            var snapshot = Snapshot;
            var release = overview.Target.Release;
            var read = false;
            foreach (var i in overview.Items.Where(i => i.Scope == InstalledScope.User && i.Loose is null && i.CustomRecord is null))
            {
                // По метке новее ничего нет — файлы не читаются.
                if (i.ActiveVersion is not { } installed || !snapshot.ByName.TryGetValue(i.Name, out var package)
                    || InstalledOverviewService.MatchCatalog(snapshot, i.Name, installed, release).UpdateTo is null)
                    continue;
                int Settled() => package.Versions.Count(v => FileCompat.Best(v, release) is { Url: { } u } && files.IsSettled(u));
                var before = Settled();
                await files.FindUpdateAsync(package, installed, release, ct).ConfigureAwait(false);
                read |= Settled() != before;
            }

            return read;
        }

        public bool OpenFolder(string path) => sp.GetRequiredService<WindowsPlatform>().Folders.Open(path);

        public bool RevealFile(string path) => sp.GetRequiredService<WindowsPlatform>().Folders.Reveal(path);
    }

    /// <summary>Найденные Rhino (заполняется при запуске).</summary>
    internal sealed class TargetsHolder
    {
        public IReadOnlyList<RhinoTarget> Targets { get; set; } = [];
    }

    /// <summary>Progress без SynchronizationContext: значение уходит в обработчик сразу (UI-поток — через IUiDispatcher).</summary>
    private sealed class ImmediateProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    /// <summary>Возврат фокуса окну (FR-55a): пересканирование не чаще раза в 2 с.</summary>
    public void OnWindowActivated() => Get<ProfileWatchService>().OnActivated();

    private IDisposable? _hostsWatch;

    /// <summary>
    /// Выход (0.4.17): сначала отмена и ожидание фоновых операций, потом закрытие базы. Операция не закончилась вовремя —
    /// база не закрывается (её журнал подхватит следующий запуск), иначе обрыв посреди запроса.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        var log = Get<IAppLog>();
        var operations = Get<BackgroundOperations>();
        _statusTimer?.Stop();
        _gh2Timer?.Stop();
        Get<RhinoNotes>().Stop();
        var gh2Check = Get<PluginSwitches>().IsOffering ? Task.CompletedTask : _gh2Check; // окно с вопросом закрытие не держит
        _hostsWatch?.Dispose();
        Get<ProfileWatchService>().Dispose();
        Get<MainWindowViewModel>().Detach();
        var installed = Get<InstalledViewModel>().LastRefresh;
        var stopped = Task.Run(async () =>
        {
            var done = await operations.StopAsync(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(2)).ConfigureAwait(false);
            if (!done)
                log.Warning("Выход: операции ещё идут: " + string.Join(", ", operations.Unfinished()) + ".");
            foreach (var (what, task) in new[] { ("иконки", Get<IconLoader>().StopAsync()), ("список Grasshopper 2", gh2Check), ("скан «Установленных»", installed.ContinueWith(_ => { }, TaskScheduler.Default)) })
            {
                if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false) == task)
                    continue;
                log.Warning($"Выход: не закончилось: {what}.");
                done = false;
            }

            return done;
        }).GetAwaiter().GetResult();
        _disposed = true;
        FileParseCache.Store = null;
        if (stopped)
            _core.Dispose();
        else
            log.Warning("Выход: фоновые операции не закончились вовремя — база не закрывается.");
        log.Info("YakUI завершает работу");
    }
}
