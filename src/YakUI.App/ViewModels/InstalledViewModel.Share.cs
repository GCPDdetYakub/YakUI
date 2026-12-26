using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using YakUI.App.Resources;
using YakUI.Core.Install;

namespace YakUI.App.ViewModels;

/// <summary>
/// «Поделиться» (FR-106): выделенные плагины обеих панелей (нет выделения — все) → «Список» (.txt) или «Архив» (.zip) для
/// выбранной версии Rhino. package — только строкой; local package — <c>.yak</c> из папки версии; manual — файлы с <c>.ghuser</c>.
/// </summary>
public sealed partial class InstalledViewModel
{
    /// <summary>Диалог «Сохранить как»: заголовок, имя, расширение, фильтр; null — отмена (задаёт приложение).</summary>
    public Func<string, string, string, string, Task<string?>>? PickSaveFile { get; set; }

    /// <summary>Передаются только отмеченные галочками в обеих панелях (FR-106).</summary>
    private IReadOnlyList<InstalledRowViewModel> SharedRows => [.. Packages.Marked, .. ThirdParty.Marked];

    private bool CanShare() => !Busy && SingleTarget is not null && PickSaveFile is not null && SharedRows.Count > 0;

    /// <summary>Почему «Поделиться» неактивна (FR-30a); null — активна.</summary>
    public string? ShareReason => SingleTarget is null ? Strings.Imp_NeedTarget : SharedRows.Count == 0 ? Strings.Lc_NothingChecked : null;

    /// <summary>Тип строки по FR-55c: manual — Libraries / своя папка / UserObjects; package — имя есть в каталоге; иначе local package.</summary>
    internal static ShareEntry EntryOf(InstalledRowViewModel r)
    {
        if (r.Item.Loose is { } loose)
        {
            var place = loose.Kind switch
            {
                LooseKind.UserObjects => "UserObjects",
                LooseKind.Libraries => "Libraries",
                _ => Strings.Share_OwnFolder,
            };
            return new ShareEntry(r.Title, r.Version, ShareKind.Manual, place);
        }

        if (r.Item.CustomRecord is { Mode: InstallMode.GhLibraries or InstallMode.Custom } rec)
            return new ShareEntry(r.Title, r.Version, ShareKind.Manual, rec.Mode == InstallMode.GhLibraries ? "Libraries" : Strings.Share_OwnFolder);
        return new ShareEntry(r.Name, r.Version, r.IsThirdParty ? ShareKind.LocalPackage : ShareKind.Package);
    }

    /// <summary>Имена файлов дистрибутивов версии в кэше каталога (имя, версия); задаёт AppHost.</summary>
    internal static Func<string, string, IReadOnlyList<string>>? CatalogFilenames { get; set; }

    /// <summary>Тег .yak в архиве: пакет каталога — тег исходного дистрибутива; иначе — по ссылке на RhinoCommon/Grasshopper, иначе any-any.</summary>
    private static string? ShareTagOf(InstalledRowViewModel r, ShareEntry entry)
    {
        if (entry.Kind == ShareKind.Package && entry.Version is { } v && CatalogFilenames?.Invoke(entry.Name, v) is { Count: > 0 } names
            && YakUI.Core.Install.ShareList.TagFromCatalog(names, r.Item.Target.Major) is { } fromCatalog)
            return fromCatalog;
        try
        {
            return r.Item.VersionDirectory is { } dir && Directory.Exists(dir) ? ThirdPartyPackageInstaller.PredictTag(dir).Original : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Файлы для архива: local package — папка версии; manual — файлы плагина и его объекты (UserObjects).</summary>
    internal static ShareItem ItemOf(InstalledRowViewModel r)
    {
        var entry = EntryOf(r);
        if (entry.Kind is ShareKind.LocalPackage or ShareKind.Package)
            return new ShareItem(entry, r.Item.VersionDirectory, [], ShareTagOf(r, entry)); // папка активной версии → .yak (FR-106)
        if (entry.Kind != ShareKind.Manual)
            return new ShareItem(entry, null, []);

        var files = new List<ShareFile>();
        void AddTree(string root, string prefix)
        {
            if (File.Exists(root))
            {
                files.Add(new ShareFile(root, prefix + Path.GetFileName(root)));
                return;
            }

            if (!Directory.Exists(root))
                return;
            var full = Path.GetFullPath(root).TrimEnd('\\') + "\\";
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                files.Add(new ShareFile(f, prefix + Path.GetFullPath(f)[full.Length..]));
        }

        if (r.Item.Loose is { } loose)
        {
            AddTree(loose.Kind == LooseKind.Libraries && File.Exists(loose.Location) ? loose.Location : loose.SourceRoot, "");
            foreach (var b in loose.BoundLocations)
                AddTree(b, "UserObjects\\"); // привязанные .ghuser (FR-57c) — вместе с плагином
        }
        else if (r.Item.CustomRecord is { } rec)
        {
            AddTree(rec.Path, "");
            // FR-57c: объекты, разложенные YakUI в UserObjects\<Имя>\, — тоже часть плагина.
            foreach (var link in rec.Links.Where(l => l.EndsWith(".ghuser", StringComparison.OrdinalIgnoreCase)))
                AddTree(link, "UserObjects\\");
            // 0.4.16: части колоды — объекты, привязанные к установке (DecodingSpaces: «UserObjects\Decoding Spaces»).
            foreach (var g in r.Item.BoundGroups)
                AddTree(g.Location, "UserObjects\\");
        }

        // FR-57d: модули Python плагина — manual\<Имя>\scripts\…; при открытии архива снова идут в scripts.
        foreach (var py in r.Item.PythonModules.Concat((r.Item.CustomRecord?.Links ?? []).Where(l => l.EndsWith(".py", StringComparison.OrdinalIgnoreCase)))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
            AddTree(py, "scripts\\");

        // Один файл — одна запись архива.
        files = files.GroupBy(f => f.EntryName, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
        return new ShareItem(entry, null, files);
    }

    /// <summary>«Список» — .txt (FR-106).</summary>
    [RelayCommand(CanExecute = nameof(CanShare))]
    private async Task ShareList()
    {
        if (SingleTarget is not { } target || PickSaveFile is null)
            return;
        var path = await PickSaveFile(Strings.Share_List, $"YakUI-Rhino{target.Major}-{DateTime.Today:yyyy-MM-dd}.txt", "txt", "Text");
        if (path is null)
            return;
        var text = YakUI.Core.Install.ShareList.Format(target.Major, DateTime.Today, SharedRows.Select(EntryOf));
        await File.WriteAllTextAsync(path, text, new System.Text.UTF8Encoding(false));
        ActionMessage = string.Format(CultureInfo.CurrentCulture, Strings.Share_Saved, path);
    }

    /// <summary>«Архив» — .zip (FR-106), без предупреждения о лицензиях.</summary>
    [RelayCommand(CanExecute = nameof(CanShare))]
    private async Task ShareArchive()
    {
        if (SingleTarget is not { } target || PickSaveFile is null)
            return;
        var path = await PickSaveFile(Strings.Share_Archive, $"YakUI-Rhino{target.Major}-{DateTime.Today:yyyy-MM-dd}.zip", "zip", "ZIP");
        if (path is null)
            return;
        var items = SharedRows.Select(ItemOf).ToList();
        IsUninstalling = true;
        try
        {
            await Task.Run(() => YakUI.Core.Install.ShareList.WriteArchive(path, target.Major, DateTime.Today, items));
            ActionMessage = string.Format(CultureInfo.CurrentCulture, Strings.Share_Saved, path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ActionMessage = string.Format(CultureInfo.CurrentCulture, Strings.Share_Failed, e.Message);
        }
        finally
        {
            IsUninstalling = false;
        }
    }
}
