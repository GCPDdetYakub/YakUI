using System.Globalization;
using YakUI.App.Resources;
using YakUI.Core.Install;
using YakUI.Core.Logging;
using YakUI.Core.Settings;
using YakUI.Core.Targets;

namespace YakUI.App.Services;

/// <summary>Решения пользователя перед установкой пакета (0.4.19): что сделать после неё.</summary>
public sealed record InstallDecision(IReadOnlyList<ComponentConflict> Disable, Gh2Action Gh2);

public enum Gh2Action
{
    None,

    /// <summary>Часть для Grasshopper 2 отключается: <c>.rhp</c> → <c>.rhp.off</c>.</summary>
    Off,

    /// <summary>Сначала поставить Grasshopper 2, часть оставить включённой.</summary>
    InstallFirst,

    /// <summary>Grasshopper 2 уже стоит — часть включена и добавляется в его список.</summary>
    Keep,

    /// <summary>Часть включена, но пользователь не захотел добавлять её в список — показать, как сделать это самому.</summary>
    KeepUnlisted,
}

public sealed record PluginSwitchesDeps(
    IDialogService Dialogs,
    IUiDispatcher Ui,
    InstallRegistry Registry,
    AppSettings Settings,
    Action Save,
    Func<RhinoTarget, CancellationToken, Task<InstalledOverview>> Overview,
    Func<RhinoTarget, CancellationToken, Task> InstallGrasshopper2,
    Func<bool> IsRhinoRunning,
    Gh2PluginList Gh2List,
    string WorkDirectory,
    OperationJournal? Journal = null,
    IAppLog? Log = null,
    YakUI.Core.Platform.IMarkOfTheWeb? Motw = null);

/// <summary>
/// 0.4.19: отключение ручного плагина в одной версии Rhino (<c>.no&lt;N&gt;</c>, FR-57g), конфликт одинаковых компонентов
/// при установке (FR-57g) и часть пакета для Grasshopper 2 (<c>.rhp.off</c> и строка в списке
/// плагинов Grasshopper 2, FR-57f). Список общий для всех версий Rhino — меняется, только когда закрыты все.
/// </summary>
public sealed class PluginSwitches(PluginSwitchesDeps d)
{
    // ---- .no<N> ----

    /// <summary>Отключить или включить плагин из Libraries в версии Rhino; null — пользователь отказался.</summary>
    public async Task<UninstallOutcome?> SetLoadedAsync(InstalledItem item, int major, bool on)
    {
        if (item.SwitchFiles.Count == 0 || !GhNoLoad.CanSwitch(major))
            return null;
        var files = item.SwitchFiles.Select(f => GhNoLoad.FileFor(f, major)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var text = F(on ? Strings.Sw_EnableConfirm : Strings.Sw_DisableConfirm, item.Name, major) + Environment.NewLine
                   + string.Join(Environment.NewLine, files.Select(f => "• " + f));
        if (!await d.Dialogs.ConfirmAsync(F(on ? Strings.Sw_EnableTitle : Strings.Sw_DisableTitle, major), text, on ? Strings.Sw_Enable : Strings.Sw_Disable))
            return null;
        try
        {
            SetLoaded(item, major, on);
            return new UninstallOutcome(true, F(on ? Strings.Sw_Enabled : Strings.Sw_Disabled, item.Name, major));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            d.Log?.Error($"{item.Name}: .no{major}: {e.Message}", e);
            return new UninstallOutcome(false, F(Strings.Status_Failed, e.Message));
        }
    }

    private void SetLoaded(InstalledItem item, int major, bool on)
    {
        using var rir = RirLock.Enter(); // FR-57b: изменения в Libraries — под мьютексом RIR
        var changed = on ? GhNoLoad.Enable(item.SwitchFiles, major) : GhNoLoad.Disable(item.SwitchFiles, major);
        if (item.CustomRecord is { } rec && d.Registry.All().FirstOrDefault(r => r.Id == rec.Id) is { } current)
        {
            var links = on ? current.Links.Except(changed, StringComparer.OrdinalIgnoreCase) : current.Links.Union(changed, StringComparer.OrdinalIgnoreCase);
            d.Registry.Add(current with { Links = links.ToList() });
        }

        Remember(item.PackageKey, item.AllMajors);
        d.Journal?.Write("plugin-switch", $"{item.Name} → Rhino {major}", on ? "enabled" : "disabled", details: new { files = changed });
        d.Log?.Info($"{item.Name}: {(on ? "включён" : "отключён")} в Rhino {major} ({string.Join(", ", changed)}).");
    }

    /// <summary>Какие версии Rhino были установлены при выборе: появившаяся позже загрузит плагин — пометка в строке.</summary>
    public void Remember(string path, IReadOnlyList<int> majors)
    {
        (d.Settings.GhKnownMajors ??= new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase))[path] = majors.ToList();
        d.Save();
    }

    // ---- Пометка Windows «из интернета» (FR-101d) ----

    /// <summary>«Разблокировать»: снять пометку со всех файлов плагина; null — нечего или пользователь отказался.</summary>
    public async Task<UninstallOutcome?> UnblockAsync(InstalledItem item)
    {
        const int Shown = 10;
        if (d.Motw is not { } motw)
            return null;
        var files = InstalledItem.FilesOf(item).Where(motw.Has).ToList();
        if (files.Count == 0)
            return null;
        var text = F(Strings.Motw_Confirm, item.Name, files.Count) + Environment.NewLine
                   + string.Join(Environment.NewLine, files.Take(Shown).Select(f => "• " + f)) + (files.Count > Shown ? Environment.NewLine + "…" : "");
        if (!await d.Dialogs.ConfirmAsync(Strings.Motw_Title, text, Strings.Motw_Unblock))
            return null;
        files.ForEach(motw.Remove);
        var left = files.Where(motw.Has).ToList();
        d.Journal?.Write("unblock", item.Name, left.Count == 0 ? "ok" : "partial", details: new { files, left });
        d.Log?.Info($"{item.Name}: пометка Windows «из интернета» снята с файлов: {files.Count - left.Count} из {files.Count}.");
        return left.Count == 0
            ? new UninstallOutcome(true, F(Strings.Motw_Done, item.Name, files.Count))
            : new UninstallOutcome(false, F(Strings.Motw_Left, string.Join(", ", left)));
    }

    // ---- Grasshopper 2 ----

    private static string Gh2Key(RhinoTarget target, string package) => StandardInstaller.TargetKey(target) + "|" + package.ToLowerInvariant();

    private bool IsGh2Off(RhinoTarget target, string package) => d.Settings.Gh2Off?.Contains(Gh2Key(target, package), StringComparer.OrdinalIgnoreCase) == true;

    private void SetGh2Choice(RhinoTarget target, string package, bool off, bool unlisted = false)
    {
        var key = Gh2Key(target, package);
        if (Set(d.Settings.Gh2Off ??= [], off) | Set(d.Settings.Gh2Unlisted ??= [], unlisted))
            d.Save();

        bool Set(List<string> list, bool on)
        {
            if (on == list.Contains(key, StringComparer.OrdinalIgnoreCase))
                return false;
            if (on)
                list.Add(key);
            else
                list.RemoveAll(k => k.Equals(key, StringComparison.OrdinalIgnoreCase));
            return true;
        }
    }

    /// <summary>Есть версия пакета в профиле; нет — установка чистая, прежние ответы пользователя не действуют.</summary>
    private static bool IsInstalled(RhinoTarget target, string package)
    {
        var dir = Path.Combine(target.UserPackagesDirectory, package);
        return Directory.Exists(dir) && Directory.EnumerateDirectories(dir).Any();
    }

    public static bool HasGrasshopper2(RhinoTarget target) =>
        new[] { target.UserPackagesDirectory, target.AllUsersPackagesDirectory }.Any(root =>
        {
            var dir = Path.Combine(root, Gh2Part.Package);
            return Directory.Exists(dir) && Directory.EnumerateDirectories(dir).Any();
        });

    /// <summary>«Grasshopper 2: отключено · Включить» и обратно.</summary>
    public async Task<UninstallOutcome?> SetGrasshopper2Async(InstalledItem item, bool on)
    {
        if (item.Scope != InstalledScope.User || Gh2Part.In(item.Name, item.VersionDirectory) is not { Count: > 0 } files)
            return null;
        if (d.IsRhinoRunning())
            return new UninstallOutcome(false, Strings.Gh2_CloseRhino);
        var text = F(on ? Strings.Gh2_OnConfirm : Strings.Gh2_OffConfirm, item.Name) + Environment.NewLine + string.Join(Environment.NewLine, files.Select(f => "• " + f))
                   + Environment.NewLine + F(on ? Strings.Gh2_ListAdd : Strings.Gh2_ListRemove, d.Gh2List.FilePath);
        if (!await d.Dialogs.ConfirmAsync("Grasshopper 2", text, on ? Strings.Sw_Enable : Strings.Sw_Disable))
            return null;
        try
        {
            var now = SwitchGh2(item.Target, item.Name, item.ActiveVersion, files, on);
            SetGh2Choice(item.Target, item.Name, off: !on);
            if (!on)
                return new UninstallOutcome(true, F(Strings.Gh2_OffDone, item.Name));
            var listed = Register(item.Target, item.Name, now);
            NoteUpdated(item.Target, item.Name); // обновила консоль — строка могла остаться от прежней версии
            return new UninstallOutcome(true, F(Strings.Gh2_OnDone, item.Name) + Environment.NewLine + listed);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            d.Log?.Error($"{item.Name}: часть для Grasshopper 2: {e.Message}", e);
            return new UninstallOutcome(false, F(Strings.Status_Failed, e.Message));
        }
    }

    private IReadOnlyList<string> SwitchGh2(RhinoTarget target, string package, string? version, IReadOnlyList<string> files, bool on)
    {
        var now = Gh2Part.Switch(files, on);
        // FR-46: переименованное — в реестр установок (если пакет ставил YakUI).
        if (version is not null && d.Registry.Find(StandardInstaller.TargetKey(target), package, version) is { } rec)
        {
            var links = rec.Links.Where(l => !Gh2Part.IsOff(l));
            d.Registry.Add(rec with { Links = (on ? links : links.Concat(now)).ToList() });
        }

        if (!on && !d.IsRhinoRunning())
            SyncList(target, package, []); // .rhp.off — строка не нужна; Rhino открыт — при следующем сканировании
        d.Journal?.Write("gh2-part", $"{package} {version} (Rhino {target.Major})", on ? "enabled" : "disabled", details: new { files = now });
        return now;
    }

    /// <summary>Добавить часть в список Grasshopper 2 (подтверждено пользователем); Rhino открыт — запись ждёт его закрытия.</summary>
    private string Register(RhinoTarget target, string package, IReadOnlyList<string> rhp)
    {
        foreach (var f in rhp.Where(f => !d.Gh2List.Contains(f))) // уже добавлена самим пользователем — строка его
            d.Registry.SetGh2Line(new Gh2Line(f, StandardInstaller.TargetKey(target), package, Written: false));
        if (d.IsRhinoRunning())
        {
            Wait(target, package);
            return Strings.Gh2_ListLater;
        }

        SyncList(target, package, rhp);
        return Strings.Gh2_Listed;
    }

    /// <summary>
    /// 0.4.24: файл новой версии на месте <paramref name="line"/>: по месту внутри папки версии (net7.0\…), потом по имени;
    /// автор переименовал файл — единственный новый вместо единственного старого (<paramref name="only"/>).
    /// </summary>
    private static string? Successor(string packageDirectory, string line, IReadOnlyList<string> now, bool only) =>
        now.FirstOrDefault(f => f.Equals(line, StringComparison.OrdinalIgnoreCase))
        ?? now.FirstOrDefault(f => Inside(packageDirectory, f).Equals(Inside(packageDirectory, line), StringComparison.OrdinalIgnoreCase))
        ?? now.FirstOrDefault(f => Path.GetFileName(f).Equals(Path.GetFileName(line), StringComparison.OrdinalIgnoreCase))
        ?? (only && now.Count == 1 ? now[0] : null);

    /// <summary>Путь внутри папки версии: <c>…\&lt;Имя&gt;\&lt;Версия&gt;\net7.0\a.rhp</c> → <c>net7.0\a.rhp</c>.</summary>
    private static string Inside(string packageDirectory, string file) =>
        Path.GetRelativePath(packageDirectory, file).Split(Path.DirectorySeparatorChar, 2)[^1];

    private static bool IsUnder(string file, string directory) =>
        file.StartsWith(directory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private readonly object _listGate = new();

    /// <summary>
    /// Свои строки списка — по файлам пакета: новая версия — путь заменяется, файла больше нет — строка удаляется. Строку
    /// убрал пользователь — она больше не наша. Чужие строки не меняются.
    /// </summary>
    private void SyncList(RhinoTarget target, string package, IReadOnlyList<string> rhp)
    {
        lock (_listGate) // сканирование, операция и проверка после закрытия Rhino — из разных потоков
            SyncListCore(target, package, rhp);
    }

    private void SyncListCore(RhinoTarget target, string package, IReadOnlyList<string> rhp)
    {
        var key = StandardInstaller.TargetKey(target);
        var replace = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var add = new List<string>();
        var gone = new List<string>();
        var ours = new List<string>();
        var lines = OwnLines(target, package);
        foreach (var line in lines)
        {
            var to = Successor(Path.Combine(target.UserPackagesDirectory, package), line.Path, rhp, only: lines.Count == 1);
            var listed = d.Gh2List.Contains(line.Path);
            if (line.Written && listed && line.Path.Equals(to, StringComparison.OrdinalIgnoreCase))
                continue;
            gone.Add(line.Path);
            if (line.Written && !listed)
            {
                d.Log?.Info($"Список плагинов Grasshopper 2: {package} — строки YakUI в списке больше нет, её убрали не через YakUI: {line.Path}");
                continue; // убрал пользователь
            }

            if (line.Written)
                replace[line.Path] = to;
            else if (to is not null)
                add.Add(to);
            if (to is not null)
                ours.Add(to);
        }

        if (gone.Count == 0)
            return;
        var changed = d.Gh2List.Edit(replace, add);
        gone.ForEach(d.Registry.RemoveGh2Line);
        ours.ForEach(f => d.Registry.SetGh2Line(new Gh2Line(f, key, package, Written: true)));
        if (changed)
        {
            d.Journal?.Write("gh2-list", $"{package} (Rhino {target.Major})", "ok", details: new { file = d.Gh2List.FilePath, replace, add });
            d.Log?.Info($"Список плагинов Grasshopper 2: {package} — добавлено {add.Count}, заменено или удалено {replace.Count}.");
        }
    }

    private List<Gh2Line> OwnLines(RhinoTarget target, string package) =>
        d.Registry.Gh2Lines().Where(l => l.TargetKey == StandardInstaller.TargetKey(target) && l.Package.Equals(package, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>
    /// При сканировании, когда Rhino закрыт: повторить выбор «отключено» после обновления пакета (YakUI или менеджер Rhino),
    /// обновить свои строки в списке Grasshopper 2, удалить строки удалённых пакетов.
    /// </summary>
    public void RepeatGrasshopper2(RhinoTarget target, IReadOnlyCollection<InstalledItem> items)
    {
        var key = StandardInstaller.TargetKey(target);
        var packages = d.Registry.Gh2Lines().Where(l => l.TargetKey == key).Select(l => l.Package).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var listed = ListedUnder(target);
        if ((packages.Count == 0 && listed.Count == 0 && d.Settings.Gh2Off is not { Count: > 0 }) || d.IsRhinoRunning())
            return;
        foreach (var name in packages)
        {
            // Прежняя версия, ожидающая удаления, стоит в списке рядом с новой — пути берутся из активной.
            var item = items.FirstOrDefault(i => i.Scope == InstalledScope.User && i.Status != InstalledStatus.PendingRemoval && i.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            // Пакет на диске есть, а прочитать его не вышло — не трогать.
            if (item is null ? Directory.Exists(Path.Combine(target.UserPackagesDirectory, name)) : item.VersionDirectory is null)
                continue;
            try
            {
                SyncList(target, name, item is null ? [] : Gh2Part.In(name, item.VersionDirectory).Where(f => !Gh2Part.IsOff(f)).ToList());
                _listErrors.TryRemove(Gh2Key(target, name), out _);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Повторы — раз в несколько секунд: в журнал — только новая ошибка.
                if (!_listErrors.TryGetValue(Gh2Key(target, name), out var known) || known != e.Message)
                    d.Log?.Warning($"Список плагинов Grasshopper 2, {name}: {e.Message}");
                _listErrors[Gh2Key(target, name)] = e.Message;
            }
        }

        if (listed.Count > 0)
            NoteOutdated(target, items);
        if (d.Settings.Gh2Off is not { Count: > 0 })
            return;
        foreach (var i in items.Where(i => i.Scope == InstalledScope.User && i.Target == target && IsGh2Off(target, i.Name)))
        {
            var files = Gh2Part.In(i.Name, i.VersionDirectory).Where(f => !Gh2Part.IsOff(f)).ToList();
            if (files.Count == 0)
                continue;
            try
            {
                SwitchGh2(target, i.Name, i.ActiveVersion, files, on: false);
                d.Log?.Info($"{i.Name} {i.ActiveVersion}: часть для Grasshopper 2 отключена снова (выбор пользователя).");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                d.Log?.Warning($"{i.Name}: повторно отключить часть для Grasshopper 2 не удалось: {e.Message}");
            }
        }
    }

    /// <summary>
    /// 0.4.20 (FR-57f): YakUI сменил версию пакета. Строка списка Grasshopper 2, добавленная не YakUI, ведёт к прежней версии —
    /// запомнить: замену предложит <see cref="OfferReplaceAsync"/>.
    /// </summary>
    public void NoteUpdated(RhinoTarget target, string package)
    {
        var key = Gh2Key(target, package);
        try
        {
            if (ForeignLines(target, package).Count == 0 || d.Settings.Gh2Replace?.Contains(key) == true)
                return;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            d.Log?.Warning($"Список плагинов Grasshopper 2, {package}: {e.Message}");
            return;
        }

        (d.Settings.Gh2Replace ??= []).Add(key);
        d.Save();
    }

    /// <summary>Все строки списка к файлам пакетов профиля этой версии Rhino; список не прочитан — пусто.</summary>
    private List<string> ListedUnder(RhinoTarget target)
    {
        try
        {
            return d.Gh2List.Paths().Where(p => IsUnder(p, target.UserPackagesDirectory)).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            d.Log?.Warning($"Список плагинов Grasshopper 2: {e.Message}");
            return [];
        }
    }

    /// <summary>
    /// 0.4.24 (FR-57f): пакет обновил не YakUI (менеджер пакетов Rhino), а чужая строка ведёт к неактивной версии — Rhino удаляет
    /// такие папки при запуске. Замену предложит <see cref="OfferReplaceAsync"/>; отказ для этой версии запоминается.
    /// </summary>
    private void NoteOutdated(RhinoTarget target, IReadOnlyCollection<InstalledItem> items)
    {
        foreach (var i in items.Where(i => i.Scope == InstalledScope.User && i.Status != InstalledStatus.PendingRemoval && i.VersionDirectory is not null))
        {
            var key = Gh2Key(target, i.Name);
            if (d.Settings.Gh2Replace?.Contains(key) == true || d.Settings.Gh2Declined?.Contains(key + "|" + i.ActiveVersion) == true)
                continue;
            try
            {
                var old = ForeignLines(target, i.Name).Where(l => !IsUnder(l, i.VersionDirectory!)).ToList();
                if (old.Count == 0)
                    continue;
                var parts = Gh2Part.In(i.Name, i.VersionDirectory);
                // Части в новой версии нет — строка мешает, только когда файла уже нет; часть отключена — строка не трогается.
                if (parts.Count == 0 ? old.All(File.Exists) : parts.All(Gh2Part.IsOff))
                    continue;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                d.Log?.Warning($"Список плагинов Grasshopper 2, {i.Name}: {e.Message}");
                continue;
            }

            (d.Settings.Gh2Replace ??= []).Add(key);
            d.Save();
        }
    }

    /// <summary>Отказ от замены — до следующей смены версии.</summary>
    private void Decline(RhinoTarget target, InstalledItem item)
    {
        var key = Gh2Key(target, item.Name) + "|";
        var declined = d.Settings.Gh2Declined ??= [];
        declined.RemoveAll(k => k.StartsWith(key, StringComparison.OrdinalIgnoreCase));
        declined.Add(key + item.ActiveVersion);
        d.Save();
    }

    // ---- Замена после закрытия Rhino ----

    private int _catching;
    private string? _settled;
    private string? _catchError;

    /// <summary>Свои строки, которые не удалось записать (пакет → ошибка): попытка повторяется.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _listErrors = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>О каких пакетах сказано «Закройте Rhino, но не YakUI»; значение — итог, null — ещё ждёт.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (RhinoTarget Target, string Package, Gh2ListOutcome? Outcome, string? Error)> _waiting =
        new(StringComparer.OrdinalIgnoreCase);

    private void Wait(RhinoTarget target, string package)
    {
        foreach (var old in _waiting.Where(w => w.Value.Outcome is Gh2ListOutcome.Updated or Gh2ListOutcome.Kept))
            _waiting.TryRemove(old); // прежние операции в новом итоге не участвуют
        _waiting[Gh2Key(target, package)] = (target, package, null, null);
    }

    /// <summary>Итог отложенной записи в список (для сообщения в карточке); null — Rhino ещё открыт или окно ждёт ответа.</summary>
    public (Gh2ListOutcome Outcome, string? Error)? ListOutcome(string? package)
    {
        var all = _waiting.Values.Where(w => package is null || w.Package.Equals(package, StringComparison.OrdinalIgnoreCase)).ToList();
        if (all.FirstOrDefault(w => w.Outcome == Gh2ListOutcome.Failed) is { Package: not null } failed)
            return (Gh2ListOutcome.Failed, failed.Error);
        if (all.Count == 0 || all.Any(w => w.Outcome is null))
            return null;
        return (all.Any(w => w.Outcome == Gh2ListOutcome.Kept) ? Gh2ListOutcome.Kept : Gh2ListOutcome.Updated, null);
    }

    /// <param name="done">Проход при закрытом Rhino закончен: что осталось — не заменено.</param>
    private void Resolve(List<(RhinoTarget Target, string Line, string? Active, bool Exists)> pending, bool done)
    {
        foreach (var (key, w) in _waiting.Where(w => w.Value.Outcome is null or Gh2ListOutcome.Failed))
        {
            var folder = Path.Combine(w.Target.UserPackagesDirectory, w.Package);
            if (!pending.Any(p => p.Target == w.Target && IsUnder(p.Line, folder)))
                _waiting.TryUpdate(key, w with { Outcome = Gh2ListOutcome.Updated, Error = null }, w);
            else if (done)
                _waiting.TryUpdate(key, _listErrors.TryGetValue(key, out var error)
                    ? w with { Outcome = Gh2ListOutcome.Failed, Error = error }
                    : w with { Outcome = Gh2ListOutcome.Kept, Error = null }, w);
        }
    }

    /// <summary>Окно с вопросом о строке списка ждёт ответа.</summary>
    public bool IsOffering => Volatile.Read(ref _offering) != 0;

    /// <summary>
    /// 0.4.24 (FR-57f): замена, отложенная из-за открытого Rhino, выполняется сразу после его закрытия и для всех версий Rhino.
    /// Раньше её делало только сканирование, а оно идёт по выбранной версии и только при изменении папок: Rhino закрыли и
    /// запустили снова — в списке оставался путь к удалённой версии («Missing File»). Вызывается раз в несколько секунд; пока
    /// менять нечего, читаются только список, реестр и <c>manifest.txt</c>.
    /// </summary>
    /// <param name="folders">Содержимое профиля этой версии Rhino.</param>
    public async Task CatchUpAsync(IReadOnlyList<RhinoTarget> targets, Func<RhinoTarget, Task<IReadOnlyCollection<InstalledItem>>> folders)
    {
        if (IsOffering || Interlocked.Exchange(ref _catching, 1) != 0)
            return;
        try
        {
            var pending = Outdated(targets);
            var state = State(pending);
            if (pending.Count == 0 || state == _settled || d.IsRhinoRunning())
            {
                Resolve(pending, done: pending.Count > 0 && state == _settled);
                return;
            }

            foreach (var target in pending.Select(p => p.Target).Distinct().ToList())
            {
                var items = await folders(target).ConfigureAwait(false);
                RepeatGrasshopper2(target, items);
                await OfferReplaceAsync(target, items).ConfigureAwait(false);
            }

            // Осталось то, что менять не нужно (отказ, отключённая часть), — не проверять снова, пока ничего не изменилось.
            var left = Outdated(targets);
            var done = !d.IsRhinoRunning() && !IsOffering;
            if (done && _listErrors.IsEmpty)
                _settled = State(left);
            Resolve(left, done);
            _catchError = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (_catchError != e.Message)
                d.Log?.Warning($"Список плагинов Grasshopper 2 после закрытия Rhino: {e.Message}");
            _catchError = e.Message;
            if (!d.IsRhinoRunning())
            {
                foreach (var (key, w) in _waiting.Where(w => w.Value.Outcome is null))
                    _waiting.TryUpdate(key, w with { Outcome = Gh2ListOutcome.Failed, Error = e.Message }, w);
            }
        }
        finally
        {
            Volatile.Write(ref _catching, 0);
        }
    }

    private static string State(IEnumerable<(RhinoTarget Target, string Line, string? Active, bool Exists)> pending) =>
        string.Join('\n', pending.Select(p => $"{p.Line}|{p.Active}|{p.Exists}"));

    /// <summary>Строки к неактивной версии пакета или к исчезнувшему файлу и свои строки, ещё не записанные в список.</summary>
    private List<(RhinoTarget Target, string Line, string? Active, bool Exists)> Outdated(IReadOnlyList<RhinoTarget> targets)
    {
        var result = new List<(RhinoTarget, string, string?, bool)>();
        var own = d.Registry.Gh2Lines();
        var listed = d.Gh2List.Paths();
        foreach (var target in targets)
        {
            var key = StandardInstaller.TargetKey(target);
            var waiting = own.Where(l => l.TargetKey == key && !l.Written).Select(l => l.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var line in listed.Where(Gh2Part.IsRhp).Concat(waiting).Where(p => IsUnder(p, target.UserPackagesDirectory)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var parts = Path.GetRelativePath(target.UserPackagesDirectory, line).Split(Path.DirectorySeparatorChar);
                if (parts.Length < 3)
                    continue;
                var manifest = Path.Combine(target.UserPackagesDirectory, parts[0], "manifest.txt");
                var active = File.Exists(manifest) ? File.ReadAllText(manifest).Trim() : null;
                var exists = File.Exists(line);
                if (waiting.Contains(line) || !exists || (active is not null && !BuiltInInstaller.SameVersion(active, parts[1])))
                    result.Add((target, line, active, exists));
            }
        }

        return result;
    }

    /// <summary>Строки, добавленные не YakUI, к файлам этого пакета в профиле этой версии Rhino.</summary>
    private List<string> ForeignLines(RhinoTarget target, string package)
    {
        var folder = Path.Combine(target.UserPackagesDirectory, package);
        var own = d.Registry.Gh2Lines().Select(l => l.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return d.Gh2List.Paths().Where(p => IsUnder(p, folder) && Gh2Part.IsRhp(p) && !own.Contains(p)).ToList();
    }

    private int _offering;

    /// <summary>
    /// 0.4.20 (FR-57f): после обновления предложить заменить путь в чужой строке; 0.4.21: в новой версии нет части для
    /// Grasshopper 2, а файла уже нет — предложить убрать строку. Только при закрытом Rhino — иначе при
    /// следующем сканировании. Строка остаётся чужой: при следующем обновлении — снова с вопросом. Отказ — до следующего обновления.
    /// </summary>
    public async Task OfferReplaceAsync(RhinoTarget target, IReadOnlyCollection<InstalledItem> items)
    {
        if (d.Settings.Gh2Replace is not { Count: > 0 } || d.IsRhinoRunning() || Interlocked.Exchange(ref _offering, 1) != 0)
            return;
        try
        {
            foreach (var key in d.Settings.Gh2Replace.ToList())
            {
                var item = items.FirstOrDefault(i => i.Scope == InstalledScope.User && i.Status != InstalledStatus.PendingRemoval
                                                     && i.VersionDirectory is not null && key == Gh2Key(target, i.Name));
                if (item is null)
                    continue; // другая версия Rhino или пакет сейчас не читается
                try
                {
                    if (await ReplaceForeignAsync(target, item).ConfigureAwait(false) && d.Settings.Gh2Replace.Remove(key))
                        d.Save();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    d.Log?.Error($"Список плагинов Grasshopper 2, {item.Name}: {e.Message}", e);
                    if (d.Settings.Gh2Replace.Remove(key))
                        d.Save();
                    await OnUi(() => d.Dialogs.ChooseAsync("Grasshopper 2", F(Strings.Status_Failed, e.Message), [])).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            Volatile.Write(ref _offering, 0);
        }
    }

    /// <summary>true — вопрос решён; false — спросить позже: Rhino успели открыть или папка прежней версии ещё не удалена.</summary>
    private async Task<bool> ReplaceForeignAsync(RhinoTarget target, InstalledItem item)
    {
        var parts = Gh2Part.In(item.Name, item.VersionDirectory);
        if (parts.Count == 0)
            return await RemoveDeadAsync(target, item).ConfigureAwait(false);
        var now = parts.Where(f => !Gh2Part.IsOff(f)).ToList();
        var package = Path.Combine(target.UserPackagesDirectory, item.Name);
        var replace = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var foreign = ForeignLines(target, item.Name);
        foreach (var line in foreign)
        {
            var to = Successor(package, line, now, only: foreign.Count == 1);
            if (to is not null && !to.Equals(line, StringComparison.OrdinalIgnoreCase))
                replace[line] = to;
        }

        if (replace.Count == 0)
            return true;
        var text = F(Strings.Gh2_ReplaceAsk, item.Name, item.ActiveVersion) + Environment.NewLine
                   + string.Join(Environment.NewLine, replace.Select(r => "• " + r.Key + Environment.NewLine + "→ " + r.Value)) + Environment.NewLine
                   + F(Strings.Gh2_ReplaceNote, d.Gh2List.FilePath);
        if (!await OnUi(() => d.Dialogs.ConfirmAsync("Grasshopper 2", text, Strings.Gh2_ReplaceYes)).ConfigureAwait(false))
        {
            d.Journal?.Write("gh2-list", $"{item.Name} (Rhino {target.Major})", "declined", details: new { replace });
            Decline(target, item);
            return true;
        }

        if (d.IsRhinoRunning())
            return false;
        lock (_listGate)
            d.Gh2List.Edit(replace, []);
        d.Journal?.Write("gh2-list", $"{item.Name} (Rhino {target.Major})", "ok", details: new { file = d.Gh2List.FilePath, replace });
        d.Log?.Info($"Список плагинов Grasshopper 2: {item.Name} — путь заменён на версию {item.ActiveVersion} (подтверждено пользователем).");
        return true;
    }

    /// <summary>0.4.21 (FR-57f): в поставленной версии нет части для Grasshopper 2 — убрать чужие строки к исчезнувшим файлам.</summary>
    private async Task<bool> RemoveDeadAsync(RhinoTarget target, InstalledItem item)
    {
        var foreign = ForeignLines(target, item.Name);
        var dead = foreign.Where(f => !File.Exists(f)).ToDictionary(f => f, _ => (string?)null, StringComparer.OrdinalIgnoreCase);
        if (dead.Count == 0)
            return foreign.Count == 0;
        var text = F(Strings.Gh2_RemoveAsk, item.Name, item.ActiveVersion) + Environment.NewLine
                   + string.Join(Environment.NewLine, dead.Keys.Select(f => "• " + f)) + Environment.NewLine
                   + F(Strings.Gh2_ReplaceNote, d.Gh2List.FilePath);
        if (!await OnUi(() => d.Dialogs.ConfirmAsync("Grasshopper 2", text, Strings.Gh2_RemoveYes)).ConfigureAwait(false))
        {
            d.Journal?.Write("gh2-list", $"{item.Name} (Rhino {target.Major})", "declined", details: new { remove = dead.Keys });
            Decline(target, item);
            return true;
        }

        if (d.IsRhinoRunning())
            return false;
        lock (_listGate)
            d.Gh2List.Edit(dead, []);
        d.Journal?.Write("gh2-list", $"{item.Name} (Rhino {target.Major})", "ok", details: new { file = d.Gh2List.FilePath, remove = dead.Keys });
        d.Log?.Info($"Список плагинов Grasshopper 2: {item.Name} {item.ActiveVersion} — строк убрано: {dead.Count} (подтверждено пользователем).");
        return true;
    }

    private static string Instruction(IReadOnlyList<string> rhp) => Strings.Gh2_Register + Environment.NewLine + string.Join(Environment.NewLine, rhp.Select(f => "• " + f));

    // ---- Вопросы перед установкой пакета ----

    /// <summary>
    /// Одинаковые компоненты с ручным плагином и часть для Grasshopper 2. null — не ставить. Можно вызывать из фонового
    /// потока: окна открываются в потоке интерфейса.
    /// </summary>
    /// <param name="gh2Asked">Ответ про Grasshopper 2, полученный до скачивания (частичное чтение); null — спросить по файлу.</param>
    public async Task<InstallDecision?> AskAsync(RhinoTarget target, string package, string source, CancellationToken ct, Gh2Action? gh2Asked = null)
    {
        PackageProbe probe;
        try
        {
            probe = PackageProbe.Read(package, source, d.WorkDirectory);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            d.Log?.Warning($"{package}: содержимое перед установкой не прочитано: {e.Message}");
            return new InstallDecision([], gh2Asked ?? Gh2Action.None);
        }

        var disable = new List<ComponentConflict>();
        if (probe.Components.Count > 0)
        {
            var overview = await d.Overview(target, ct).ConfigureAwait(false);
            foreach (var c in ComponentConflict.Find(probe.Components, overview.Items))
            {
                var text = F(Strings.Conf_Text, target.Major, c.Item.Name, c.Item.ActiveVersion) + Environment.NewLine
                           + (c.Common < c.OldTotal ? F(Strings.Conf_Part, c.Common, c.OldTotal, target.Major) : F(Strings.Conf_All, c.OldTotal));
                if (c.CanDisableOld)
                {
                    if (await OnUi(() => d.Dialogs.ChooseAsync(Strings.Conf_Title, text, [F(Strings.Conf_DisableOld, target.Major), Strings.Conf_Skip], closeButton: false)).ConfigureAwait(false) != 0)
                        return null;
                    disable.Add(c);
                }
                else if (await OnUi(() => d.Dialogs.ChooseAsync(Strings.Conf_Title, text + Environment.NewLine + F(Strings.Conf_CannotDisable, target.Major),
                             [Strings.Conf_Skip, Strings.Imp_InstallAnyway], closeButton: false)).ConfigureAwait(false) != 1)
                {
                    return null;
                }
            }
        }

        var gh2 = gh2Asked ?? Gh2Action.None;
        if (gh2Asked is null && probe.HasGrasshopper2)
        {
            if (await AskGrasshopper2Async(target, package).ConfigureAwait(false) is not { } answer)
                return null;
            gh2 = answer;
        }

        if (gh2 == Gh2Action.InstallFirst)
            await d.InstallGrasshopper2(target, ct).ConfigureAwait(false);
        return new InstallDecision(disable, gh2);
    }

    /// <summary>
    /// 0.4.22 (FR-57f, п. 7): вопрос про часть для Grasshopper 2 — до установки, и чистой, и при смене версии. null — не ставить.
    /// При смене версии (<paramref name="update"/>) не повторяется, если строка списка уже есть (путь заменит <see cref="Apply"/>) или
    /// пользователь уже отказался её добавлять.
    /// </summary>
    public async Task<Gh2Action?> AskGrasshopper2Async(RhinoTarget target, string package, bool update = false)
    {
        var installed = IsInstalled(target, package);
        if (!Gh2Part.IsSupported(target.Major) || (installed && IsGh2Off(target, package)))
            return Gh2Action.Off; // Grasshopper 2 есть только для Rhino 8 и новее; или пользователь уже отказался
        var known = d.Registry.Gh2Lines().Any(l => l.TargetKey == StandardInstaller.TargetKey(target) && l.Package.Equals(package, StringComparison.OrdinalIgnoreCase));
        if (update && (known || d.Settings.Gh2Unlisted?.Contains(Gh2Key(target, package), StringComparer.OrdinalIgnoreCase) == true || HasForeignLine(target, package)))
            return Gh2Action.None;
        if (HasGrasshopper2(target))
        {
            // Подтверждено раньше — второй раз не спрашивать, путь заменится сам.
            var text = F(Strings.Gh2_AskList, package) + Environment.NewLine + F(Strings.Gh2_ListAdd, d.Gh2List.FilePath);
            return (known && installed) || await OnUi(() => d.Dialogs.ConfirmAsync("Grasshopper 2", text, Strings.Gh2_AskListYes)).ConfigureAwait(false)
                ? Gh2Action.Keep : Gh2Action.KeepUnlisted;
        }

        return await OnUi(() => d.Dialogs.ChooseAsync("Grasshopper 2", Strings.Gh2_Ask + Environment.NewLine + F(Strings.Gh2_ListAdd, d.Gh2List.FilePath),
            [Strings.Gh2_AskYes, Strings.Gh2_AskNo])).ConfigureAwait(false) switch
        {
            0 => Gh2Action.InstallFirst,
            1 => Gh2Action.Off,
            _ => null,
        };
    }

    private bool HasForeignLine(RhinoTarget target, string package)
    {
        try
        {
            return ForeignLines(target, package).Count > 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            d.Log?.Warning($"Список плагинов Grasshopper 2, {package}: {e.Message}");
            return false;
        }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Gh2Action> _updates = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Перед сменой версии (обновление, откат, «Обновить всё»): новая версия может принести часть для Grasshopper 2.</summary>
    public async Task BeforeUpdateAsync(InstallRequest request, CancellationToken ct)
    {
        var key = Gh2Key(request.Target, request.PackageName);
        _updates.TryRemove(key, out _);
        bool has;
        try
        {
            has = PackageProbe.HasGrasshopper2In(request.PackageName, request.YakFile);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            d.Log?.Warning($"{request.PackageName}: содержимое перед установкой не прочитано: {e.Message}");
            return;
        }

        if (!has)
            return;
        var action = await AskGrasshopper2Async(request.Target, request.PackageName, update: true).ConfigureAwait(false) ?? throw new InstallFailedException(Strings.Conf_Cancelled);
        if (action == Gh2Action.InstallFirst)
            await d.InstallGrasshopper2(request.Target, ct).ConfigureAwait(false);
        _updates[key] = action;
    }

    /// <summary>После смены версии — выполнить ответ; строки для итога.</summary>
    public IReadOnlyList<string> AfterUpdate(RhinoTarget target, VersionChangeResult r) =>
        Apply(target, new InstallDecision([], _updates.TryRemove(Gh2Key(target, r.Name), out var action) ? action : Gh2Action.None),
            new InstallResult(r.Method, r.Name, r.NewVersion, Path.Combine(target.UserPackagesDirectory, r.Name, r.NewVersion), false, r.PendingRestart, null, []));

    /// <summary>После успешной установки: отключить старый плагин, часть Grasshopper 2 — по выбору. Возвращает строки для итога.</summary>
    public IReadOnlyList<string> Apply(RhinoTarget target, InstallDecision decision, InstallResult installed)
    {
        var lines = new List<string>();
        try
        {
            foreach (var c in decision.Disable)
            {
                SetLoaded(c.Item, target.Major, on: false);
                lines.Add(F(Strings.Sw_Disabled, c.Item.Name, target.Major));
            }

            if (decision.Gh2 != Gh2Action.None && Gh2Part.In(installed.Name, installed.VersionDirectory) is { Count: > 0 } files)
            {
                var off = decision.Gh2 == Gh2Action.Off;
                var now = SwitchGh2(target, installed.Name, installed.Version, files, on: !off);
                SetGh2Choice(target, installed.Name, off, unlisted: decision.Gh2 == Gh2Action.KeepUnlisted);
                if (decision.Gh2 == Gh2Action.KeepUnlisted && !d.IsRhinoRunning())
                    SyncList(target, installed.Name, []); // строка от прежней, удалённой установки — не нужна
                lines.Add(!off ? (decision.Gh2 == Gh2Action.KeepUnlisted ? Instruction(now) : Register(target, installed.Name, now))
                    : Gh2Part.IsSupported(target.Major) ? F(Strings.Gh2_OffDone, installed.Name) : F(Strings.Gh2_OffOldRhino, target.Major));
            }
            else if (decision.Gh2 == Gh2Action.None && Directory.Exists(installed.VersionDirectory))
            {
                // 0.4.24: строка списка уже есть — путь к новой версии сразу; Rhino открыт — после его закрытия (CatchUpAsync).
                if (!d.IsRhinoRunning())
                    SyncList(target, installed.Name, Gh2Part.In(installed.Name, installed.VersionDirectory).Where(f => !Gh2Part.IsOff(f)).ToList());
                else if (OwnLines(target, installed.Name).Select(l => l.Path).Concat(ForeignLines(target, installed.Name)).Any(l => !IsUnder(l, installed.VersionDirectory)))
                {
                    Wait(target, installed.Name);
                    lines.Add(Strings.Gh2_ReplaceLater);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            d.Log?.Error($"{installed.Name}: после установки: {e.Message}", e);
            lines.Add(F(Strings.Status_Failed, e.Message));
        }

        NoteUpdated(target, installed.Name);
        return lines;
    }

    private Task<T> OnUi<T>(Func<Task<T>> show)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        d.Ui.Post(async () =>
        {
            try
            {
                tcs.SetResult(await show());
            }
            catch (Exception e)
            {
                tcs.SetException(e);
            }
        });
        return tcs.Task;
    }

    private static string F(string text, params object?[] args) => string.Format(CultureInfo.CurrentCulture, text, args);
}
