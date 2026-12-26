using Avalonia;
using YakUI.Platform.Windows;

namespace YakUI.App;

internal static class Program
{
    /// <summary>Право быть единственным окном YakUI (NFR-05a); null в тестах.</summary>
    internal static SingleInstance? Instance { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        // FR-89e: вспомогательный процесс с правами администратора — только восстановление hosts из копии YakUI.
        if (args.Length == 2 && args[0] == YakUI.Core.Hosts.HostsRestore.Argument)
            return RestoreHosts(args[1]);

        var paths = new WindowsPlatformPaths();

        // 21.9: запущен изнутри MSIX-приложения (кнопка в Claude, установщик оттуда) — Windows перенаправила бы запись
        // в существующие файлы данных в папку пакета, и лог с базой «пропали» бы из %LOCALAPPDATA%\YakUI.
        // Перезапуск через Проводник — вне пакета. Один раз: метка в %TEMP% не даёт зациклиться.
        if (!paths.IsPortable && WindowsPackageContext.DetectRedirectingPackage(paths.DataDirectory) is not null && Environment.ProcessPath is { } exe
            && TryMarkRelaunch() && WindowsPackageContext.RelaunchOutsidePackage(exe))
            return 0;

        // 16.1: portable-версия (portable.flag) в папке без права записи, например в Program Files.
        if (paths.IsPortable && !YakUI.Core.Platform.DirectoryAccess.CanWrite(paths.DataDirectory))
        {
            YakUI.Core.Localization.UiLanguage.Apply(YakUI.Core.Settings.AppLanguage.System);
            WindowsMessageBox.Warning(Resources.Strings.AppTitle, string.Format(System.Globalization.CultureInfo.CurrentCulture,
                Resources.Strings.Portable_NotWritable, AppContext.BaseDirectory));
            return 1;
        }
        var acquired = SingleInstance.TryAcquire(paths.DataDirectory);
        // Окно уже открыто — показать его и выйти. Прежний YakUI ещё завершается (окна нет, операции дописываются) — дождаться его.
        if (acquired is null && !SingleInstance.SignalExisting(paths.DataDirectory))
            acquired = SingleInstance.TryAcquire(paths.DataDirectory, TimeSpan.FromMinutes(3));
        if (acquired is null)
            return 0;
        using var instance = acquired;

        Instance = instance;

        // Язык — до создания окон (FR-82); испорченные настройки не мешают запуску.
        try
        {
            YakUI.Core.Localization.UiLanguage.Apply(new YakUI.Core.Settings.SettingsStore(paths.ConfigDirectory).Load().Language);
        }
        catch (Exception)
        {
            YakUI.Core.Localization.UiLanguage.Apply(YakUI.Core.Settings.AppLanguage.System);
        }

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>Метка «уже перезапускались» не старше минуты — защита от повторного перезапуска по кругу.</summary>
    private static bool TryMarkRelaunch()
    {
        try
        {
            var marker = Path.Combine(Path.GetTempPath(), "YakUI-relaunch.flag");
            if (File.Exists(marker) && DateTime.UtcNow - File.GetLastWriteTimeUtc(marker) < TimeSpan.FromMinutes(1))
                return false;
            File.WriteAllText(marker, DateTime.UtcNow.ToString("O"));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Источник — только копия YakUI (<c>hosts.yakui.bak</c>), цель — системный hosts, вычисленный здесь же.</summary>
    private static int RestoreHosts(string backupPath)
    {
        try
        {
            if (!string.Equals(Path.GetFileName(backupPath), "hosts.yakui.bak", StringComparison.OrdinalIgnoreCase) || !File.Exists(backupPath))
                return 2;
            YakUI.Core.Hosts.HostsRestore.Apply(backupPath, WindowsHostsPlatform.SystemHostsPath);
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
