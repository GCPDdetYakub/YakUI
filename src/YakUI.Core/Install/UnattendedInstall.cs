using YakUI.Core.Localization;
using YakUI.Core.Logging;
using YakUI.Core.Platform;
using YakUI.Core.Targets;

namespace YakUI.Core.Install;

/// <summary>
/// 0.4.20: установка пакета без вопросов (консоль). Те же компоненты, что у ручного плагина (FR-57g) — пакет не ставится;
/// часть для Grasshopper 2 (FR-57f) отключается (<c>.rhp.off</c>). Выбор пользователя в окне при этом не меняется.
/// </summary>
/// <param name="workDirectory">Куда временно извлекаются сборки для чтения.</param>
public sealed class UnattendedInstall(InstallRegistry registry, Gh2PluginList gh2List, Func<bool> isRhinoRunning, string workDirectory, OperationJournal? journal = null)
{
    /// <summary>Плагины вне профиля пакетов: установки YakUI в Libraries и своей папке и всё, что лежит там само.</summary>
    public static IReadOnlyList<InstalledItem> ManualPlugins(RhinoTarget target, InstallRegistry registry)
    {
        var grasshopper = Path.GetDirectoryName(target.GrasshopperLibrariesDirectory.TrimEnd('\\'))!;
        var own = registry.All().Where(r => r.Mode is InstallMode.GhLibraries or InstallMode.Custom).ToList();
        var loose = GhLooseScanner.Scan(target.GrasshopperLibrariesDirectory, Path.Combine(grasshopper, "UserObjects"),
            own.SelectMany(r => r.Links.Append(r.Path)).ToList(), DateTime.Today,
            settingsFolders: GrasshopperSettings.ReadAssemblyFolders(Path.Combine(grasshopper, GrasshopperSettings.FileName)));
        return InstalledItem.MarkSwitches(
            [.. own.Where(r => Directory.Exists(r.Path)).Select(r => InstalledItem.FromCustom(target, r)), .. loose.Select(l => InstalledItem.FromLoose(target, l))],
            [target.Major], null);
    }

    /// <summary>Почему пакет нельзя поставить без вопросов; null — можно.</summary>
    /// <param name="source">Файл <c>.yak</c> или распакованная папка.</param>
    public string? ConflictFor(RhinoTarget target, string package, string source)
    {
        var components = PackageProbe.Read(package, source, workDirectory).Components;
        if (components.Count == 0)
            return null;
        var found = ComponentConflict.Find(components, ManualPlugins(target, registry));
        if (found.Count == 0)
            return null;

        var major = target.Major;
        var lines = found.Select(c => L.T("Unattended.Conflict",
            $"{package} не установлен: компоненты уже есть в плагине {c.Item.Name} {c.Item.ActiveVersion} — совпадает {c.Common} из {c.OldTotal}. Grasshopper в Rhino {major} не загрузит оба. Папка плагина: {c.Item.PackageDirectory}")).ToList();
        var names = string.Join(", ", found.Select(c => c.Item.Name));
        lines.Add(L.T("Unattended.HowTo",
            $"Как поставить: в окне YakUI выберите Rhino {major}, откройте «Установленные», отметьте {names} и нажмите «Отключить в Rhino {major}». Потом установите пакет в окне или повторите команду. Остальные версии Rhino это не затронет."));
        journal?.Write("install", $"{package} → Rhino {major}", "conflict", details: found.Select(c => new { c.Item.Name, c.Item.PackageDirectory, c.Common, c.OldTotal }));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Отключить часть для Grasshopper 2 поставленного пакета; возвращает, что сообщить (пусто — такой части нет).</summary>
    public IReadOnlyList<string> TurnOffGrasshopper2(RhinoTarget target, string package, string version, string directory)
    {
        var files = Gh2Part.In(package, directory);
        if (files.Count == 0)
            return [];
        try
        {
            var off = Gh2Part.Switch(files, on: false);
            var key = StandardInstaller.TargetKey(target);
            if (registry.Find(key, package, version) is { } rec) // FR-46
                registry.Add(rec with { Links = rec.Links.Where(l => !Gh2Part.IsOff(l)).Concat(off).ToList() });
            RemoveOwnLines(key, package);
            journal?.Write("gh2-part", $"{package} {version} (Rhino {target.Major})", "disabled", details: new { files = off });
            return [L.T("Unattended.Gh2Off", $"Часть {package} для Grasshopper 2 отключена (.rhp.off): {string.Join(", ", off.Select(Path.GetFileName))}."),
                Gh2Part.IsSupported(target.Major)
                    ? L.T("Unattended.Gh2HowTo", $"Включить: в окне YakUI — «Установленные», {package}, «Grasshopper 2: включить».")
                    : L.T("Unattended.Gh2OldRhino", $"В Rhino {target.Major} нет Grasshopper 2.")];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [L.T("Unattended.Gh2Failed", $"Отключить часть {package} для Grasshopper 2 не удалось: {e.Message}")];
        }
    }

    /// <summary>Строки, которые раньше добавил YakUI; Rhino открыт — их уберёт окно при сканировании.</summary>
    private void RemoveOwnLines(string key, string package)
    {
        var own = registry.Gh2Lines().Where(l => l.TargetKey == key && l.Package.Equals(package, StringComparison.OrdinalIgnoreCase)).ToList();
        if (own.Count == 0 || isRhinoRunning())
            return;
        gh2List.Edit(own.Where(l => l.Written).ToDictionary(l => l.Path, _ => (string?)null, StringComparer.OrdinalIgnoreCase), []);
        own.ForEach(l => registry.RemoveGh2Line(l.Path));
    }
}
