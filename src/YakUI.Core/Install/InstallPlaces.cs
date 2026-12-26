using System.Globalization;

namespace YakUI.Core.Install;

/// <summary>
/// Тег места установки (FR-55c): тип (<c>package</c>, <c>local package</c>, <c>manual</c> или <c>disabled · Revit …</c>),
/// версия Rhino (для мест в <c>packages</c>) и уточнение места (имя своей папки у <c>manual</c>).
/// </summary>
public sealed record PlaceTag(string Kind, int? RhinoMajor = null, string? Where = null)
{
    /// <summary>Текст тега: для выбранной версии Rhino — без номера; при «Любой версии» — с номером (<c>package · R7</c>).</summary>
    public string Text(bool withRhino) =>
        Kind + (withRhino && RhinoMajor is { } m ? string.Create(CultureInfo.InvariantCulture, $" · R{m}") : "") + (Where is { } w ? " · " + w : "");

    /// <summary><c>manual</c> действует во всех версиях Rhino (подсказка тега, FR-55c).</summary>
    public bool IsManual => Kind == InstallPlaces.Manual;
}

/// <summary>
/// Теги места установки (FR-55c), только для выбранной версии Rhino: <c>package</c> (в <c>packages</c>, имя есть в каталоге),
/// <c>local package</c> (в <c>packages</c>, имени в каталоге нет), <c>manual</c> (в <c>Libraries</c> — без уточнения;
/// своя папка и папка из настроек Grasshopper — <c>manual · &lt;папка&gt;</c>). Подписи — только на английском.
/// </summary>
public static class InstallPlaces
{
    public const string Package = "package";
    public const string LocalPackage = "local package";
    public const string Manual = "manual";

    /// <summary>
    /// Проставить теги строкам одной версии Rhino: <paramref name="profile"/> — имена пакетов в её <c>packages</c>,
    /// <paramref name="inCatalog"/> — есть ли имя в каталоге.
    /// </summary>
    public static IReadOnlyList<InstalledItem> Tag(IReadOnlyList<InstalledItem> items, int rhinoMajor, IReadOnlyCollection<string> profile, Func<string, bool> inCatalog)
    {
        var manual = items.Where(i => ManualPlace(i) is not null)
            .GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(i => ManualPlace(i)!).Distinct().ToList(), StringComparer.OrdinalIgnoreCase);
        return items.Select(i =>
        {
            var tags = new List<PlaceTag>();
            if (profile.Contains(i.Name, StringComparer.OrdinalIgnoreCase))
                tags.Add(new PlaceTag(inCatalog(i.Name) ? Package : LocalPackage, rhinoMajor));
            if (manual.TryGetValue(i.Name, out var places))
                tags.AddRange(places);
            return i with { Places = tags };
        }).ToList();
    }

    /// <summary>Место manual: в Libraries — без уточнения, своя папка — её имя (FR-55c); null — не manual.</summary>
    public static PlaceTag? ManualPlace(InstalledItem item)
    {
        if (item.Loose is { } loose)
        {
            return loose.Kind switch
            {
                LooseKind.Libraries => new PlaceTag(Manual),
                LooseKind.Link or LooseKind.SettingsFolder => new PlaceTag(Manual, null, FolderName(loose.LinkTarget ?? loose.Location)),
                _ => null, // UserObjects — не место плагина, а его объекты
            };
        }

        return item.CustomRecord?.Mode switch
        {
            InstallMode.GhLibraries => new PlaceTag(Manual),
            InstallMode.Custom => new PlaceTag(Manual, null, FolderName(item.CustomRecord.Root ?? item.CustomRecord.Path)),
            _ => null,
        };
    }

    private static string FolderName(string path) => Path.GetFileName(path.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : path;
}
