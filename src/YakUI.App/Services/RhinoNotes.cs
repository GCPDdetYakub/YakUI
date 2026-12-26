using System.Text.RegularExpressions;
using YakUI.App.Resources;
using YakUI.Core.Compat;
using YakUI.Core.Localization;

namespace YakUI.App.Services;

/// <summary>Чем кончилась запись в список плагинов Grasshopper 2, отложенная до закрытия Rhino (FR-57f).</summary>
public enum Gh2ListOutcome
{
    Updated,

    /// <summary>Строка осталась прежней: пользователь отказался или менять нечего (часть отключена).</summary>
    Kept,

    /// <summary>Записать не вышло; YakUI повторяет попытку.</summary>
    Failed,
}

/// <summary>
/// 0.4.24: строки итога, верные только при открытом Rhino («загрузится после перезапуска», «папка удалится после закрытия»,
/// «Закройте Rhino, но не YakUI»). Rhino закрыли — они убираются из показанного сообщения, а вместо строки о списке
/// Grasshopper 2 видно, обновлён ли он и можно ли закрыть YakUI.
/// </summary>
/// <param name="isRhinoRunning">Открыт ли Rhino этой версии; null — любой.</param>
/// <param name="list">Отложенная запись в список: пакет (null — все) → итог и ошибка; null — ещё ждёт.</param>
/// <param name="closed">Rhino закрыт, сообщение обновлено: пересканировать (удаление папок прежних версий, статусы).</param>
public sealed class RhinoNotes(Func<RhinoRelease?, bool> isRhinoRunning, Func<string?, (Gh2ListOutcome Outcome, string? Error)?> list, Action closed,
    TimeSpan? interval = null)
{
    private readonly TimeSpan _interval = interval ?? TimeSpan.FromSeconds(1);
    private volatile bool _stopped;

    /// <summary>Слой окна заменён (смена языка) или YakUI закрывается.</summary>
    public void Stop() => _stopped = true;

    /// <summary>«Закройте Rhino, но не YakUI» уже говорит о закрытии Rhino — остальные строки об этом лишние.</summary>
    public static string? Compact(string? message) => HasListNote(message) ? Remove(message!, Restart()) : message;

    /// <summary>
    /// Следить за показанным сообщением, пока Rhino открыт. Показано уже другое — слежение кончается.
    /// </summary>
    public async Task FollowAsync(string? message, string? package, RhinoRelease? target, Func<string?> shown, Action<string> show)
    {
        if (message is null || (!HasListNote(message) && Remove(message, Restart()) == message))
            return;
        var last = message;
        while (true)
        {
            await Task.Delay(_interval);
            if (_stopped || shown() != last)
                return;
            var next = await Task.Run(() => After(message, package, target));
            if (_stopped || shown() != last)
                return;
            if (next is not { } n)
                continue;
            if (n.Text != last)
                show(last = n.Text);
            if (!n.Final)
                continue;
            closed();
            return;
        }
    }

    /// <summary>Сообщение после закрытия Rhino; null — ждать дальше.</summary>
    private (string Text, bool Final)? After(string message, string? package, RhinoRelease? target)
    {
        if (!HasListNote(message))
            return isRhinoRunning(target) ? null : (Remove(message, Restart()), true);
        if (list(package) is not { } r)
            return null;
        var note = r.Outcome switch
        {
            Gh2ListOutcome.Updated => Strings.Gh2_ListUpdated,
            Gh2ListOutcome.Kept => Strings.Gh2_ListKept,
            _ => string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Gh2_ListFailed, r.Error),
        };
        return (Remove(message, [.. Restart(), .. ListNotes()]) + Environment.NewLine + note, r.Outcome != Gh2ListOutcome.Failed);
    }

    private static bool HasListNote(string? message) => message is not null && ListNotes().Any(n => Regex.IsMatch(message, n));

    private static IEnumerable<string> ListNotes() => [Regex.Escape(Strings.Gh2_ReplaceLater), Regex.Escape(Strings.Gh2_ListLater)];

    private static IEnumerable<string> Restart() =>
    [
        Regex.Escape(Strings.Card_InstallRestart), Regex.Escape(Strings.Un_Restart), Regex.Escape(Strings.Inst_StatusPendingRestart),
        // Версия в тексте ядра — любая.
        Regex.Escape(Core.Install.VersionChanger.OldFolderLater("\u0001")).Replace("\u0001", @"\S+", StringComparison.Ordinal),
    ];

    /// <summary>Убрать фразы из строк; строка, где больше ничего нет, — тоже.</summary>
    private static string Remove(string message, IEnumerable<string> phrases)
    {
        var all = string.Join('|', phrases);
        return string.Join(Environment.NewLine, message.Split(Environment.NewLine)
            .Select(l => Regex.IsMatch(l, all) ? Regex.Replace(l, " ?(" + all + ")", "").TrimEnd(' ', '—') : l)
            .Where(l => l.Length > 0));
    }
}
