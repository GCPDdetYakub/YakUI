using System.Globalization;

namespace YakUI.Core.Platform;

/// <summary>Как поставлен YakUI — только для строки запуска в логе (FR-90; в «О программе» не показывается, FR-80b): установщиком, ZIP или ZIP с <c>portable.flag</c>.</summary>
public enum AppVariant
{
    Installed,
    Zip,
    Portable,

    /// <summary>Сборка разработчика: запуск из <c>bin\Debug</c> или <c>bin\Release</c> проекта.</summary>
    Developer,
}

/// <summary>
/// Сведения о запуске для «О программе» (FR-80b) и строки запуска в логе (FR-90): версия, вариант, путь к программе,
/// папки данных, настроек и логов. <see cref="PackageFamily"/> — YakUI запущен изнутри MSIX-приложения (например, из
/// Claude): Windows перенаправляет запись в уже существующие файлы AppData в папку пакета (<see cref="RedirectedDataDirectory"/>).
/// </summary>
public sealed record AppEnvironment(
    string Version,
    AppVariant Variant,
    string ExePath,
    string DataDirectory,
    string ConfigDirectory,
    string LogsDirectory,
    string? PackageFamily)
{
    /// <summary>Вариант по файлам рядом с программой: <c>portable.flag</c> — переносимая, деинсталлятор Inno Setup — установленная.</summary>
    public static AppVariant DetectVariant(string appDirectory, bool isPortable) =>
        isPortable ? AppVariant.Portable
        : File.Exists(Path.Combine(appDirectory, "unins000.exe")) ? AppVariant.Installed
        : IsDeveloperBuild(appDirectory) ? AppVariant.Developer
        : AppVariant.Zip;

    /// <summary>Папка программы внутри <c>…\bin\Debug\…</c> или <c>…\bin\Release\…</c> — сборка из исходников.</summary>
    internal static bool IsDeveloperBuild(string appDirectory)
    {
        var parts = Path.GetFullPath(appDirectory).Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i + 1 < parts.Length; i++)
        {
            if (parts[i].Equals("bin", StringComparison.OrdinalIgnoreCase)
                && (parts[i + 1].Equals("Debug", StringComparison.OrdinalIgnoreCase) || parts[i + 1].Equals("Release", StringComparison.OrdinalIgnoreCase)))
                return true;
        }

        return false;
    }


    /// <summary>
    /// Куда Windows перенаправляет запись при запуске изнутри MSIX-пакета: <c>%LOCALAPPDATA%\Packages\&lt;пакет&gt;\LocalCache\Local\YakUI</c>.
    /// null — не в пакете или переносимая версия (данные рядом с программой не перенаправляются).
    /// </summary>
    public string? RedirectedDataDirectory
    {
        get
        {
            if (PackageFamily is null || Variant == AppVariant.Portable)
                return null;
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var relative = Path.GetRelativePath(local, DataDirectory);
            return relative.StartsWith("..", StringComparison.Ordinal)
                ? null
                : Path.Combine(local, "Packages", PackageFamily, "LocalCache", "Local", relative);
        }
    }

    /// <summary>Строка запуска в логе (FR-90): версия, вариант, папка данных и путь к программе.</summary>
    public string StartLine() =>
        string.Create(CultureInfo.InvariantCulture,
            $"YakUI {Version} запущен; вариант: {VariantName}; данные: {DataDirectory}; программа: {ExePath}")
        + (PackageFamily is null ? "" : $"; запущен из пакета {PackageFamily} — запись перенаправляется в {RedirectedDataDirectory}");

    private string VariantName => Variant switch
    {
        AppVariant.Installed => "установленная",
        AppVariant.Portable => "ZIP (portable)",
        AppVariant.Developer => "сборка разработчика",
        _ => "ZIP",
    };
}
