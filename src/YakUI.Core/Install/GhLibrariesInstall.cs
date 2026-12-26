using YakUI.Core.Localization;

namespace YakUI.Core.Install;

/// <summary>
/// Импорт архива или папки без <c>.yak</c> в режиме «Grasshopper Libraries» (FR-101a): в
/// <c>%APPDATA%\Grasshopper\Libraries\&lt;Имя&gt;\</c> копируется всё содержимое папки архива, где лежит <c>.gha</c>, как
/// есть — включая родные библиотеки, которых нет в ссылках сборок (Elk 2.2.2: GDAL, GEOS, PROJ). Если в архиве подпапки сред
/// (net48, net7.0…) — только net48 (папка общая для Rhino 7, 8 и Rhino.Inside), раскладка — <see cref="PluginLayout"/>.
/// Имя папки — по файлу <c>.gha</c>; <c>.ghuser</c> идут в <c>UserObjects\&lt;Имя&gt;\</c>, а не в Libraries.
/// Папка общая для всех версий Rhino и Rhino.Inside.Revit — об этом предупреждает окно установки.
/// </summary>
public static class GhLibrariesInstall
{
    /// <summary>
    /// Копирует папку как есть (без <c>.ghuser</c>) во временную папку рядом с Libraries и атомарно ставит её на место
    /// <paramref name="destination"/> (прежняя «своя» папка заменяется).
    /// </summary>
    public static void Place(PluginLayoutPlan plan, string librariesDirectory, string destination)
    {
        Directory.CreateDirectory(librariesDirectory);
        var temp = Path.Combine(librariesDirectory, ".yakui-tmp-" + Guid.NewGuid().ToString("N"));
        var old = destination + ".yakui-old-" + Guid.NewGuid().ToString("N");
        try
        {
            PluginLayout.CopyTo(plan, temp);
            if (!Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories).Any())
                throw new InstallFailedException(L.T("FileImport.72", $"В архиве нет .gha, .ghpy, .rhp или .ghuser."));
            if (Directory.Exists(destination))
                DirectoryMove.Run(destination, old);
            DirectoryMove.Run(temp, destination);
            BuiltInInstaller.DeleteQuietly(old);
        }
        catch
        {
            BuiltInInstaller.DeleteQuietly(temp);
            if (Directory.Exists(old) && !Directory.Exists(destination))
                Directory.Move(old, destination);
            throw;
        }
    }
}
