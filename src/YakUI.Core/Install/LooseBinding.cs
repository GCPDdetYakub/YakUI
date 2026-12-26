namespace YakUI.Core.Install;

/// <summary>
/// FR-57c: привязка <c>.ghuser</c> к плагинам manual и имена строк (manual и local package).
/// Привязка — только по тому, что подтверждают файлы, по порядку: (1) GUID — <c>BaseID</c> объектов совпадает с
/// <c>ComponentGuid</c> компонентов ровно одного плагина (кластеры не участвуют); (2) одинаковое имя папки в
/// <c>Libraries</c> и <c>UserObjects</c>; (3) одинаковая вкладка Grasshopper (вкладка большинства <c>.ghuser</c> =
/// вкладка компонентов ровно одного плагина).
/// 0.4.16: ручная привязка (ключ группы объектов → ключ плагина, «» — отвязано) важнее автоматической; кандидаты —
/// и плагины вне реестра, и установки YakUI в Libraries / своей папке (<see cref="LoosePlugin.IsHost"/>).
/// Не привязалось — отдельная строка.
/// </summary>
public static class LooseBinding
{
    /// <summary>Привязать объекты и дать строкам имена; <paramref name="tabsOf"/> и <paramref name="categoryOf"/> подменяются в тестах.</summary>
    public static IReadOnlyList<LoosePlugin> Bind(IReadOnlyList<LoosePlugin> items,
        Func<string, IReadOnlySet<string>>? tabsOf = null, Func<IReadOnlyList<string>, string?>? categoryOf = null, Func<string, string?>? assemblyName = null,
        Func<string, IReadOnlySet<Guid>>? componentGuids = null, Func<string, Guid?>? baseIdOf = null,
        IReadOnlyDictionary<string, string>? manual = null)
    {
        componentGuids ??= GhIdentity.ComponentGuids;
        baseIdOf ??= GhIdentity.GhUserBaseId;
        tabsOf ??= GhIdentity.ComponentTabs;
        categoryOf ??= GhIdentity.MajorityCategory;
        assemblyName ??= GhIdentity.AssemblyName;

        var plugins = items.Where(p => p.Kind != LooseKind.UserObjects && (p.Files.Any(IsGha) || p.IsHost)).ToList();
        var objects = items.Where(p => p.Kind == LooseKind.UserObjects).ToList();
        var bound = new Dictionary<LoosePlugin, List<LoosePlugin>>();
        var byTab = new Dictionary<LoosePlugin, string>();
        var used = new HashSet<LoosePlugin>();
        var byHand = new HashSet<LoosePlugin>();

        // (0) Ручная привязка (0.4.16): ключ группы → ключ плагина; «» — «Отвязать», в автоматику не идёт.
        var detached = new HashSet<LoosePlugin>();
        if (manual is { Count: > 0 })
        {
            var hostsByKey = plugins.GroupBy(KeyOf, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            foreach (var o in objects)
            {
                if (!manual.TryGetValue(KeyOf(o), out var host))
                    continue;
                if (host.Length == 0)
                    detached.Add(o);
                else if (hostsByKey.TryGetValue(host, out var p))
                {
                    Add(p, o);
                    byHand.Add(o);
                }
            }
        }

        objects = objects.Where(o => !detached.Contains(o)).ToList();

        // (1) GUID: BaseID объектов = ComponentGuid компонентов ровно одного плагина.
        var guidCache = new Dictionary<LoosePlugin, IReadOnlySet<Guid>>();
        IReadOnlySet<Guid> Guids(LoosePlugin p) => guidCache.TryGetValue(p, out var g) ? g
            : guidCache[p] = p.Files.Where(IsGha).SelectMany(componentGuids).ToHashSet();
        var byGuid = new HashSet<LoosePlugin>();
        foreach (var o in objects)
        {
            var ids = o.Files.Select(baseIdOf).OfType<Guid>().ToHashSet();
            if (ids.Count == 0)
                continue;
            var match = plugins.Where(p => Guids(p).Overlaps(ids)).ToList();
            if (match.Count != 1)
                continue;
            Add(match[0], o);
            byGuid.Add(o);
        }

        // (2) одинаковое имя папки (без учёта регистра, пробелов, «_» и «-»).
        foreach (var o in objects.Where(o => !used.Contains(o) && Directory.Exists(o.Location)))
        {
            var key = GhIdentity.Normalize(FolderName(o.Location));
            var match = plugins.Where(p => GhIdentity.Normalize(FolderName(p.SourceRoot)) == key || GhIdentity.Normalize(FolderName(p.Location)) == key).ToList();
            if (match.Count != 1)
                continue;
            Add(match[0], o);
        }

        // (3) одинаковая вкладка Grasshopper (у старого ladybug 0.0.69 вкладка та же, что у нового Ladybug, — папка надёжнее).
        var tabCache = new Dictionary<LoosePlugin, IReadOnlySet<string>>();
        IReadOnlySet<string> Tabs(LoosePlugin p) => tabCache.TryGetValue(p, out var t) ? t
            : tabCache[p] = p.Files.Where(IsGha).SelectMany(tabsOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var categories = new Dictionary<LoosePlugin, string?>();
        foreach (var o in objects.Where(o => !used.Contains(o)))
        {
            var tab = categories[o] = categoryOf(o.Files)?.Trim();
            if (string.IsNullOrEmpty(tab))
                continue;
            var match = plugins.Where(p => Tabs(p).Contains(tab)).ToList();
            if (match.Count != 1)
                continue;
            Add(match[0], o);
            byTab[o] = tab;
        }

        // Имена строк.
        var result = new List<(LoosePlugin Item, string Full, bool VersionStripped)>();
        foreach (var p in items.Where(i => !used.Contains(i)))
        {
            var attached = bound.GetValueOrDefault(p) ?? [];
            var withObjects = p with
            {
                BoundObjects = [.. attached.SelectMany(o => o.Files)],
                BoundLocations = [.. attached.Select(o => o.Location)],
                Groups = [.. attached.Select(o => o with { Name = GroupTitle(o, categories.TryGetValue(o, out var c) ? c : categoryOf(o.Files)) })],
                BoundBy = attached.Count == 0 ? null
                    : attached.All(byHand.Contains) ? "manual"
                    : attached.All(byGuid.Contains) ? "guid"
                    : attached.All(o => byTab.ContainsKey(o) || byGuid.Contains(o)) ? "tab:" + string.Join(", ", attached.Where(byTab.ContainsKey).Select(o => byTab[o]).Distinct(StringComparer.OrdinalIgnoreCase))
                    : "folder",
            };
            var full = FullName(p);
            string name;
            bool stripped;
            if (p.Kind == LooseKind.UserObjects)
            {
                // (3) строка только из объектов — по вкладке большинства её .ghuser, иначе по папке.
                var tab = categories.TryGetValue(p, out var c) ? c : categoryOf(p.Files);
                name = string.IsNullOrWhiteSpace(tab) ? Clean(full, out stripped) : tab.Trim();
                stripped = true; // совпало с другой строкой — версия или полное имя
            }
            else
            {
                name = PluginName(withObjects, full, assemblyName, out stripped, out var title);
                withObjects = withObjects with { AssemblyTitle = title, CleanName = name };
                // 0.4.17: имя колоды — вкладка Grasshopper; не прочиталась — прежние правила.
                if (attached.Count > 0 && DeckTab(p, attached) is { } deckTab)
                {
                    stripped = !string.Equals(StripOnlyVersion(full), full, StringComparison.Ordinal);
                    name = deckTab;
                }
            }

            result.Add((withObjects with { Name = name, FullName = full }, full, stripped));
        }

        // (5) одинаковые имена (без учёта регистра) — обеим версия или полное имя папки.
        foreach (var group in result.GroupBy(r => r.Item.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList())
        {
            // Версии нет ни у кого — обеим полное имя папки.
            var none = !group.Any(r => r.VersionStripped);
            foreach (var r in group)
            {
                if (r.VersionStripped || none)
                {
                    var i = result.IndexOf(r);
                    var name = ThirdPartyPlugin.VersionFromName(r.Full) is { } v ? r.Item.Name + " " + v : Capital(r.Full);
                    result[i] = (r.Item with { Name = name }, r.Full, false);
                }
            }
        }

        return result.Select(r => r.Item).ToList();

        // Вкладка компонентов сборки, затем — большинства объектов. Вкладок у сборки несколько (старый Ladybug: LB-Legacy и
        // HB-Legacy) — имя по папке (0.4.18). Стандартные вкладки Grasshopper («Mesh», «Params») именем не становятся.
        string? DeckTab(LoosePlugin p, List<LoosePlugin> attached)
        {
            string? CategoryOf(LoosePlugin o) => (categories.TryGetValue(o, out var c) ? c : categories[o] = categoryOf(o.Files)?.Trim()) is { Length: > 0 } t ? t : null;
            var byObjects = attached.Select(o => (Tab: CategoryOf(o), o.Files.Count)).Where(x => x.Tab is not null && !GhIdentity.IsStandardTab(x.Tab))
                .GroupBy(x => x.Tab!, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Sum(x => x.Count)).Select(g => g.Key).ToList();
            var own = Tabs(p).Where(t => !GhIdentity.IsStandardTab(t)).Select(t => t.Trim()).Where(t => t.Length > 0).Order(StringComparer.OrdinalIgnoreCase).ToList();
            return own.Count > 1 ? Clean(FullName(p), out _) : own.FirstOrDefault() ?? byObjects.FirstOrDefault();
        }

        void Add(LoosePlugin plugin, LoosePlugin o)
        {
            if (!bound.TryGetValue(plugin, out var list))
                bound[plugin] = list = [];
            list.Add(o);
            used.Add(o);
        }
    }

    /// <summary>
    /// Имя плагина manual: папка и одна из сборок называются одинаково — имя папки; иначе одно имя всех сборок
    /// (<c>GH_AssemblyInfo.Name</c> / <c>AssemblyTitle</c>), иначе имя папки. (4) Объекты привязаны по имени папки и их
    /// больше, чем сборок, — имя папки. Затем — без версии и служебного слова в конце.
    /// </summary>
    private static string PluginName(LoosePlugin p, string full, Func<string, string?> assemblyName, out bool versionStripped, out string? assemblyTitle)
    {
        var gha = p.Files.Where(IsGha).ToList();
        var folder = GhIdentity.StripVersion(full);
        assemblyTitle = null;
        string baseName;
        if (p.BoundBy == "folder" && p.BoundObjects.Count > gha.Count)
            baseName = full;
        else if (gha.Any(f => GhIdentity.Normalize(GhIdentity.StripVersion(Path.GetFileNameWithoutExtension(f))) == GhIdentity.Normalize(folder)))
            baseName = full;
        else
        {
            var names = gha.Select(assemblyName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            baseName = names.Count == 1 ? names[0] : full;
            // 0.4.13: имя из сборки не похоже ни на папку, ни на .gha (meerkat_v1.6.1 → «TheNad») — имя папки;
            // имя из сборки — в карточке и в поиске.
            if (names.Count == 1)
            {
                assemblyTitle = names[0];
                if (!LooksLike(names[0], [folder, .. gha.Select(f => Path.GetFileNameWithoutExtension(f))]))
                    baseName = full;
                else if (string.Equals(Clean(names[0], out _), Clean(full, out _), StringComparison.OrdinalIgnoreCase))
                    assemblyTitle = null;
            }
        }

        return Clean(baseName, out versionStripped);
    }

    /// <summary>
    /// Имена похожи: после <see cref="GhIdentity.Normalize"/> (без регистра и разделителей) есть общая часть —
    /// не короче 4 знаков или всё более короткое имя.
    /// </summary>
    internal static bool LooksLike(string name, IEnumerable<string> others)
    {
        var a = GhIdentity.Normalize(name).Replace(".", "", StringComparison.Ordinal);
        foreach (var other in others)
        {
            var b = GhIdentity.Normalize(other).Replace(".", "", StringComparison.Ordinal);
            var need = Math.Min(4, Math.Min(a.Length, b.Length));
            if (need == 0)
                continue;
            for (var i = 0; i + need <= a.Length; i++)
            {
                if (b.Contains(a.Substring(i, need), StringComparison.Ordinal))
                    return true;
            }
        }

        return false;
    }

    /// <summary>(1) без версии, (2) без служебного слова; ничего не осталось — как было.</summary>
    public static string Clean(string raw, out bool versionStripped)
    {
        var noVersion = StripOnlyVersion(raw);
        versionStripped = !string.Equals(noVersion, raw.Trim(), StringComparison.Ordinal);
        return Capital(GhIdentity.StripServiceWord(noVersion));
    }

    /// <summary>FR-57c: имя, взятое из папки или файла, показывается с заглавной буквы.</summary>
    public static string Capital(string name) => name.Length > 0 && char.IsLower(name[0]) ? char.ToUpperInvariant(name[0]) + name[1..] : name;

    private static string StripOnlyVersion(string raw) => GhIdentity.StripVersion(raw);

    /// <summary>Полное имя строки: папка как на диске; у файла в корне и у ссылки — имя без расширения (и без <c>.off</c>).</summary>
    private static string FullName(LoosePlugin p)
    {
        var path = p.Location.EndsWith(RirJournal.OffSuffix, StringComparison.OrdinalIgnoreCase) ? p.Location[..^RirJournal.OffSuffix.Length] : p.Location;
        return p.Kind != LooseKind.Link && Directory.Exists(path) ? FolderName(path) : Path.GetFileNameWithoutExtension(path);
    }

    private static bool IsGha(string f) => f.EndsWith(".gha", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".gha.off", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 0.4.16: ключ группы или плагина для ручной привязки — вид и имя папки (файла) как на диске:
    /// <c>UserObjects|honeybee_grasshopper_core</c>, <c>Libraries|ladybug_grasshopper</c>. Не зависит от версии Rhino.
    /// </summary>
    public static string KeyOf(LoosePlugin p)
    {
        var kind = p.Kind switch
        {
            LooseKind.UserObjects => "UserObjects",
            LooseKind.Link => "Link",
            _ => "Libraries",
        };
        return kind + "|" + (p.HostKey ?? FullName(p));
    }

    /// <summary>Подпись части «Объекты · &lt;имя&gt;»: вкладка большинства объектов, иначе папка без версии.</summary>
    private static string GroupTitle(LoosePlugin o, string? tab) =>
        tab?.Trim() is { Length: > 0 } t ? t : Clean(FullName(o), out _);

    private static string FolderName(string path) => Path.GetFileName(path.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : path;
}
