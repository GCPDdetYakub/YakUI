namespace YakUI.Core.Install;

/// <summary>Один файл переноса <c>.ghuser</c> (FR-57a): откуда, куда, есть ли уже такой файл.</summary>
public sealed record UserObjectMove(string Source, string Target, bool Exists);

/// <summary>
/// FR-57a: перенос <c>.ghuser</c> из <c>Libraries</c> / папки по <c>.ghlink</c> в <c>Grasshopper\UserObjects\&lt;Имя&gt;\</c>
/// с сохранением подпапок. Совпадающие имена не перезаписываются молча — решает вызывающий (спросить пользователя).
/// </summary>
public static class UserObjectsMover
{
    public static IReadOnlyList<UserObjectMove> Plan(LoosePlugin plugin, string userObjectsDirectory)
    {
        var root = Path.GetFullPath(plugin.SourceRoot).TrimEnd('\\') + "\\";
        var targetRoot = Path.Combine(userObjectsDirectory, plugin.Name);
        return plugin.MisplacedUserObjects.Select(f =>
        {
            var full = Path.GetFullPath(f);
            var relative = full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full[root.Length..] : Path.GetFileName(full);
            var target = Path.Combine(targetRoot, relative);
            return new UserObjectMove(full, target, File.Exists(target));
        }).ToList();
    }

    /// <summary>Перенести; совпадающие — заменить или пропустить. Возвращает перенесённые и пропущенные.</summary>
    public static (int Moved, int Skipped) Move(IReadOnlyList<UserObjectMove> plan, bool replaceExisting)
    {
        using var rir = RirLock.Enter(); // FR-57b
        var moved = 0;
        var skipped = 0;
        foreach (var m in plan)
        {
            if (m.Exists && !replaceExisting)
            {
                skipped++;
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(m.Target)!);
            File.Move(m.Source, m.Target, overwrite: replaceExisting);
            moved++;
        }

        return (moved, skipped);
    }
}
