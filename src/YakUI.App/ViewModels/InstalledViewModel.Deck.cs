using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YakUI.App.Resources;
using YakUI.Core.Install;

namespace YakUI.App.ViewModels;

/// <summary>Часть колоды (FR-57c, 0.4.16): «Сборки · имя», «Объекты · Honeybee (120)», «Python-модули · houGH.py».</summary>
public sealed partial class DeckPartViewModel(string title, string? tip, string? groupKey, InstalledRowViewModel owner)
{
    public string Title { get; } = title;

    public string? Tip { get; } = tip;

    /// <summary>Подсказка строки: полное название (в строке — с многоточием) и путь.</summary>
    public string FullTip => Tip is null ? Title : Title + Environment.NewLine + Tip;

    /// <summary>Ключ группы объектов (<c>UserObjects|…</c>) — для «Отвязать»; null — не группа.</summary>
    public string? GroupKey { get; } = groupKey;

    public bool CanUnbind => GroupKey is not null;

    public InstalledRowViewModel Owner { get; } = owner;
}

/// <summary>Колода в строке (FR-57c, 0.4.16): плагин manual / local package и всё, что к нему относится.</summary>
public sealed partial class InstalledRowViewModel
{
    private IReadOnlyList<DeckPartViewModel>? _parts;

    /// <summary>FR-57c (0.4.19): сборки → модули Python → объекты, внутри группы — по алфавиту.</summary>
    public IReadOnlyList<DeckPartViewModel> DeckParts => _parts ??= BuildParts().OrderBy(p => PartOrder(p.Title)).ThenBy(p => p.Title, StringComparer.CurrentCultureIgnoreCase).ToList();

    private static int PartOrder(string title) => title.StartsWith(Strings.Deck_Assemblies, StringComparison.Ordinal) ? 0
        : title.StartsWith(Strings.Deck_Python, StringComparison.Ordinal) ? 1 : 2;

    /// <summary>0.4.17: в плитке — одна часть и «‹ 3 / 8 ›»; высота плитки не зависит от числа частей.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentPart), nameof(PartPosition))]
    private int _partIndex;

    public DeckPartViewModel? CurrentPart => DeckParts.Count == 0 ? null : DeckParts[Math.Clamp(PartIndex, 0, DeckParts.Count - 1)];

    public string PartPosition => string.Create(CultureInfo.InvariantCulture, $"{PartIndex + 1} / {DeckParts.Count}");

    [RelayCommand]
    private void PrevPart() => PartIndex = (PartIndex + DeckParts.Count - 1) % Math.Max(1, DeckParts.Count);

    [RelayCommand]
    private void NextPart() => PartIndex = (PartIndex + 1) % Math.Max(1, DeckParts.Count);

    /// <summary>Частей больше одной — карточка показана колодой (подложенные карточки, счётчик, подстроки).</summary>
    public bool IsDeck => DeckParts.Count > 1;

    /// <summary>Вторая подложенная карточка — от трёх частей.</summary>
    public bool IsDeck3 => DeckParts.Count > 2;

    public string DeckCountText => string.Format(CultureInfo.CurrentCulture, Strings.Deck_Count, DeckParts.Count);

    /// <summary>Строка из одних объектов — её можно привязать к плагину.</summary>
    public bool IsObjectsOnly => Item.Loose is { Kind: LooseKind.UserObjects };

    /// <summary>Ключ для ручной привязки: группы (строка объектов) или плагина (Libraries / своя папка).</summary>
    public string? BindKey => Item.Loose is { } l ? LooseBinding.KeyOf(l)
        : Item.CustomRecord is { Mode: InstallMode.GhLibraries or InstallMode.Custom } r ? "Libraries|" + System.IO.Path.GetFileName(r.Path.TrimEnd('\\')) : null;

    /// <summary>Плагин, к которому можно привязать объекты: manual со сборками или установка YakUI в Libraries / своей папке.</summary>
    public bool CanHostObjects => BindKey is not null && !IsObjectsOnly;

    private List<DeckPartViewModel> BuildParts()
    {
        var parts = new List<DeckPartViewModel>();
        var gha = Item.Loose is { Kind: not LooseKind.UserObjects } l
            ? l.Files.Where(f => f.EndsWith(".gha", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".rhp", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".ghlink", StringComparison.OrdinalIgnoreCase)).ToList()
            : Item.CustomRecord is { } rec && Directory.Exists(rec.Path)
                ? SafeGha(rec.Path)
                : [];
        if (gha.Count > 0)
            parts.Add(new DeckPartViewModel(Strings.Deck_Assemblies + " · " + string.Join(", ", gha.Select(System.IO.Path.GetFileNameWithoutExtension).Distinct(StringComparer.OrdinalIgnoreCase)),
                string.Join(Environment.NewLine, gha), null, this));
        else if (Item.Loose is { Kind: LooseKind.UserObjects } own)
            parts.Add(new DeckPartViewModel(Strings.Deck_Objects + " · " + Title + $" ({own.Files.Count})", own.Location, null, this));

        // Объекты, разложенные YakUI при установке (записаны в реестре), — своя часть по каждой папке.
        if (Item.CustomRecord is { } own2)
        {
            foreach (var dir in own2.Links.Where(p => p.EndsWith(".ghuser", StringComparison.OrdinalIgnoreCase) && File.Exists(p))
                         .GroupBy(p => System.IO.Path.GetDirectoryName(p) ?? "", StringComparer.OrdinalIgnoreCase)
                         .Where(d => !Item.Groups.Any(g => string.Equals(g.Location, d.Key, StringComparison.OrdinalIgnoreCase))))
                parts.Add(new DeckPartViewModel(Strings.Deck_Objects + " · " + LooseBinding.Capital(System.IO.Path.GetFileName(dir.Key)) + $" ({dir.Count()})", dir.Key, null, this));
        }

        foreach (var g in Item.Groups)
        {
            var tip = g.Location + Environment.NewLine + BoundByText(Item.Loose?.BoundBy);
            parts.Add(new DeckPartViewModel(Strings.Deck_Objects + " · " + g.Name + $" ({g.Files.Count})", tip, LooseBinding.KeyOf(g), this));
        }

        var py = Item.PythonModules.Concat((Item.CustomRecord?.Links ?? []).Where(p => p.EndsWith(".py", StringComparison.OrdinalIgnoreCase)))
            .Select(System.IO.Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (py.Count > 0)
            parts.Add(new DeckPartViewModel(Strings.Deck_Python + " · " + string.Join(", ", py), null, null, this));
        return parts;
    }

    private static List<string> SafeGha(string root)
    {
        try
        {
            return Directory.EnumerateFiles(root, "*.gha", SearchOption.AllDirectories).Take(20).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string BoundByText(string? by) => by switch
    {
        "manual" => Strings.Deck_BoundManual,
        "guid" => Strings.Deck_BoundGuid,
        "folder" => Strings.Deck_BoundFolder,
        { } tab when tab.StartsWith("tab:", StringComparison.Ordinal) => string.Format(CultureInfo.CurrentCulture, Strings.Deck_BoundTab, tab["tab:".Length..]),
        _ => Strings.Deck_BoundAuto,
    };
}

/// <summary>Ручная привязка объектов к плагину (FR-57c, 0.4.16; образец — RIR_PluginManager 9.26).</summary>
public sealed partial class InstalledViewModel
{
    internal bool CanBind(InstalledRowViewModel? row) => !IsUninstalling && row is { IsObjectsOnly: true } && _all.Any(r => r.IsThirdParty && r.CanHostObjects && r.Item.Target == row.Item.Target);

    /// <summary>«Привязать к плагину…» — список плагинов этой версии Rhino.</summary>
    internal async Task BindAsync(InstalledRowViewModel? row)
    {
        if (!CanBind(row))
            return;
        var hosts = _all.Where(r => r.IsThirdParty && r.CanHostObjects && r.Item.Target == row!.Item.Target) // все, а не только найденные поиском
            .OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        var i = await _source.PickAsync(Strings.Deck_BindTitle, string.Format(CultureInfo.CurrentCulture, Strings.Deck_BindText, row!.Title),
            hosts.Select(h => h.Title + (h.Version is { Length: > 0 } v ? " " + v : "")).ToList(), Strings.Deck_BindButton);
        if (i >= 0)
            BindTo(row, hosts[i]);
    }

    /// <summary>Перетаскивание строки объектов на плагин.</summary>
    internal bool BindTo(InstalledRowViewModel group, InstalledRowViewModel host)
    {
        if (ReferenceEquals(group, host) || !group.IsObjectsOnly || !host.CanHostObjects || group.BindKey is not { } g || host.BindKey is not { } h)
            return false;
        _source.BindGroup(g, h);
        ActionMessage = string.Format(CultureInfo.CurrentCulture, Strings.Deck_Bound, group.Title, host.Title);
        Refresh("привязка объектов", force: true);
        return true;
    }

    /// <summary>«Отвязать»: часть — снова отдельной карточкой.</summary>
    [RelayCommand]
    private void Unbind(DeckPartViewModel? part)
    {
        if (part?.GroupKey is not { } key)
            return;
        _source.UnbindGroup(key);
        ActionMessage = string.Format(CultureInfo.CurrentCulture, Strings.Deck_Unbound, part.Title);
        Refresh("привязка объектов", force: true);
    }
}
