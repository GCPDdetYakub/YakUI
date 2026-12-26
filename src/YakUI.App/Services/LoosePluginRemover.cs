using System.Globalization;
using YakUI.App.Resources;
using YakUI.Core.Install;
using YakUI.Core.Logging;
using YakUI.Core.Platform;

namespace YakUI.App.Services;

/// <summary>
/// Удаление плагинов, поставленных не через YakUI (FR-57): подтверждение со списком файлов и папок, перемещение в Корзину
/// Windows; при запущенном Rhino — запрещено (Grasshopper держит загруженные сборки).
/// </summary>
public sealed class LoosePluginRemover(IRecycleBin bin, IDialogService dialogs, Func<bool> rhinoRunning, OperationJournal? journal = null, IAppLog? log = null)
{
    /// <summary>
    /// FR-57a: перенести .ghuser плагина в <c>UserObjects\&lt;Имя&gt;\</c> с подпапками; только при закрытом Rhino; совпадающие
    /// имена — спросить (заменить / пропустить); запись в журнал.
    /// </summary>
    public async Task<UninstallOutcome?> MoveUserObjectsAsync(LoosePlugin plugin, string userObjectsDirectory)
    {
        if (rhinoRunning())
            return new UninstallOutcome(false, Strings.Loose_RhinoRunning);
        var plan = UserObjectsMover.Plan(plugin, userObjectsDirectory);
        if (plan.Count == 0)
            return null;

        var replace = false;
        var existing = plan.Where(m => m.Exists).ToList();
        if (existing.Count > 0)
        {
            var text = string.Format(CultureInfo.CurrentCulture, Strings.Loose_MoveConflict, existing.Count) + Environment.NewLine
                       + string.Join(Environment.NewLine, existing.Take(20).Select(m => "• " + m.Target));
            var choice = await dialogs.ChooseAsync(Strings.Loose_MoveTitle, text, [Strings.Loose_MoveSkip, Strings.Loose_MoveReplace, Strings.Dlg_Cancel]);
            if (choice is < 0 or 2)
                return null;
            replace = choice == 1;
        }

        try
        {
            var (moved, skipped) = UserObjectsMover.Move(plan, replace);
            journal?.Write("move-userobjects", plugin.Name, "ok", details: new { from = plugin.SourceRoot, to = Path.Combine(userObjectsDirectory, plugin.Name), moved, skipped });
            log?.Info($"{plugin.Name}: .ghuser перенесены в UserObjects ({moved}, пропущено {skipped}).");
            return new UninstallOutcome(true, string.Format(CultureInfo.CurrentCulture, Strings.Loose_Moved, plugin.Name, moved, skipped, Path.Combine(userObjectsDirectory, plugin.Name)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log?.Error($"Перенос .ghuser {plugin.Name}: {e.Message}", e);
            return new UninstallOutcome(false, string.Format(CultureInfo.CurrentCulture, Strings.Loose_Failed, plugin.Name, e.Message));
        }
    }

    public async Task<UninstallOutcome?> RemoveAsync(IReadOnlyList<LoosePlugin> plugins)
    {
        if (plugins.Count == 0)
            return null;
        if (rhinoRunning())
            return new UninstallOutcome(false, Strings.Loose_RhinoRunning);

        // 0.4.16 (п. 6): «Удаление плагина», пути группами (папка, объекты, ссылки), полный список — по кнопке; привязанные
        // объекты (FR-57c) — вместе с плагином.
        var text = plugins.Count == 1
            ? string.Format(CultureInfo.CurrentCulture, Strings.Un_ConfirmPlugin, plugins[0].Name, plugins[0].Version)
            : string.Format(CultureInfo.CurrentCulture, Strings.Un_ConfirmPlugins, plugins.Count);
        text += Environment.NewLine + Strings.Un_ToRecycle;
        foreach (var p in plugins.Where(p => p.Kind == LooseKind.Link))
            text += Environment.NewLine + string.Format(CultureInfo.CurrentCulture, Strings.Loose_LinkKept, p.LinkTarget);
        var folders = plugins.Where(p => Directory.Exists(p.Location)).Select(p => p.Location).Concat(plugins.SelectMany(p => p.BoundLocations));
        var single = plugins.Where(p => !Directory.Exists(p.Location)).Select(p => p.Location);
        var (groups, files) = RemovalSummary.Of(folders, single);
        if (!await dialogs.ConfirmFilesAsync(Strings.Un_TitlePlugin, text, groups, files, Strings.Un_Button))
            return null;

        var lines = new List<string>();
        var ok = true;
        IDisposable rir;
        try
        {
            rir = RirLock.Enter(); // FR-57b: изменения в Libraries / UserObjects — под мьютексом RIR
        }
        catch (IOException e)
        {
            return new UninstallOutcome(false, e.Message);
        }

        using var _ = rir;
        foreach (var p in plugins)
        {
            try
            {
                var companions = File.Exists(p.Location) ? GhNoLoad.CompanionsOf(p.Location) : []; // <имя>.no<N> рядом с файлом
                bin.Recycle(p.Location);
                foreach (var f in companions)
                    bin.Recycle(f);
                foreach (var bound in p.BoundLocations)
                    bin.Recycle(bound);
                journal?.Write("uninstall", p.Name, "recycled", details: new { p.Location, kind = p.Kind.ToString() });
                lines.Add(string.Format(CultureInfo.CurrentCulture, Strings.Loose_Recycled, p.Name, p.Location));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException)
            {
                ok = false;
                log?.Error($"Корзина: {p.Location}: {e.Message}", e);
                lines.Add(string.Format(CultureInfo.CurrentCulture, Strings.Loose_Failed, p.Name, e.Message));
            }
        }

        return new UninstallOutcome(ok, string.Join(Environment.NewLine, lines));
    }
}
