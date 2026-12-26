using System.Diagnostics;
using System.Runtime.InteropServices;

namespace YakUI.Platform.Windows;

/// <summary>
/// Запуск изнутри MSIX-приложения (например, кнопкой в Claude или установщиком, запущенным оттуда): процесс получает
/// идентичность пакета, и Windows перенаправляет запись в существующие файлы AppData в папку пакета (21.9).
/// </summary>
public static partial class WindowsPackageContext
{
    private const int AppModelErrorNoPackage = 15700;
    private const int ErrorInsufficientBuffer = 122;

    /// <summary>Семейство пакета текущего процесса; null — процесс не в пакете.</summary>
    public static string? CurrentFamilyName()
    {
        try
        {
            var length = 0;
            int rc;
            unsafe
            {
                rc = GetCurrentPackageFamilyName(ref length, null);
            }

            if (rc == AppModelErrorNoPackage || rc != ErrorInsufficientBuffer)
                return null;
            var buffer = new char[length];
            unsafe
            {
                fixed (char* p = buffer)
                    rc = GetCurrentPackageFamilyName(ref length, p);
            }

            return rc == 0 ? new string(buffer, 0, Math.Max(0, length - 1)) : null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// Перенаправляет ли Windows запись в папку данных в папку MSIX-пакета (21.9). Процессы, запущенные из приложения
    /// Claude, идентичности пакета не имеют, но их запись в AppData виртуализирована — поэтому проверка по факту:
    /// пробный файл в папке данных ищется в <c>%LOCALAPPDATA%\Packages\*\LocalCache\Local\…</c> и сразу удаляется.
    /// Возвращает имя папки пакета или null. Папка данных вне <c>%LOCALAPPDATA%</c> (portable) не проверяется.
    /// </summary>
    public static string? DetectRedirectingPackage(string dataDirectory)
    {
        if (CurrentFamilyName() is { } identity)
            return identity;

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var relative = Path.GetRelativePath(local, Path.GetFullPath(dataDirectory));
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            return null;

        var probe = $".yakui-redirect-probe-{Guid.NewGuid():N}";
        var probePath = Path.Combine(dataDirectory, probe);
        try
        {
            Directory.CreateDirectory(dataDirectory);
            File.WriteAllText(probePath, "");
            var packages = Path.Combine(local, "Packages");
            if (!Directory.Exists(packages))
                return null;
            foreach (var package in Directory.EnumerateDirectories(packages))
            {
                if (File.Exists(Path.Combine(package, "LocalCache", "Local", relative, probe)))
                    return Path.GetFileName(package);
            }

            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            try
            {
                File.Delete(probePath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // пробный файл без данных — не мешает
            }
        }
    }

    /// <summary>
    /// Перезапустить программу вне пакета: через Проводник, который пакетом не является. Аргументы не передаются.
    /// Возвращает false, если запуск не удался — тогда работа продолжается с предупреждением в логе.
    /// </summary>
    public static bool RelaunchOutsidePackage(string exePath)
    {
        try
        {
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            using var p = Process.Start(new ProcessStartInfo(explorer, $"\"{exePath}\"") { UseShellExecute = false });
            return p is not null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
        {
            return false;
        }
    }

    [LibraryImport("kernel32.dll")]
    private static unsafe partial int GetCurrentPackageFamilyName(ref int packageFamilyNameLength, char* packageFamilyName);
}
