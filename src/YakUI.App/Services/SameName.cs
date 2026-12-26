using System.Globalization;
using YakUI.App.Resources;
using YakUI.Core.Install;

namespace YakUI.App.Services;

/// <summary>0.4.19 (FR-32a): плагин с именем пакета каталога, но другой сборки — ручной или поставленный из файла.</summary>
public static class SameName
{
    private static readonly char[] Digits = ['0', '1', '2', '3', '4', '5', '6', '7', '8', '9'];

    public static string? Note(InstalledOverview overview, string package)
    {
        var key = GhIdentity.Normalize(package);
        foreach (var i in overview.Items)
        {
            var how = i.Loose is not null ? Strings.Same_Manual
                : i.IsThirdParty && i.ThirdPartyRecord?.Source != InstallSource.CatalogUnverified ? Strings.Same_Local : null;
            if (how is null || i.DisabledIn.Contains(overview.Target.Major))
                continue;
            var names = new[] { i.Name, i.Loose?.CleanName, i.Loose?.FullName }.OfType<string>()
                .SelectMany(n => new[] { n, GhIdentity.StripVersion(n) })
                // «anemone1.gha» — файл плагина часто назван с номером на конце.
                .Concat(i.Loose?.GhaNames.Select(f => Path.GetFileNameWithoutExtension(f).TrimEnd(Digits)) ?? []);
            if (names.Any(n => GhIdentity.Normalize(n) == key))
                return string.Format(CultureInfo.CurrentCulture, Strings.Same_Note, overview.Target.Major, i.Name, i.ActiveVersion ?? i.Loose?.Version, how);
        }

        return null;
    }
}
