using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using YakUI.App.Resources;

namespace YakUI.App.ViewModels;

/// <summary>Карточка «технический паспорт» (FR-110e, макет G 4.8): номер, строка из трёх цифр, главная кнопка.</summary>
public sealed partial class PackageCardViewModel
{
    /// <summary>«ПАКЕТ № 002» — позиция в текущем списке каталога (задаёт каталог).</summary>
    [ObservableProperty]
    private string? _packageNumber;

    /// <summary>
    /// FR-110h (10): строка статуса — первая строка карточки: статус совместимости пакета с выбранной Rhino ЗАГЛАВНЫМИ;
    /// null — статуса нет («Любая версия», неизвестен, уточняется).
    /// </summary>
    public string? StatusLine
    {
        get
        {
            if (_target is not { } target || Item is null)
                return null;
            // 0.4.19 (FR-32a): по выбранной версии; пока список версий не пришёл — по версии из каталога.
            var (status, tag, verdict) = SelectedVersion is { } v ? (v.Status, v.StatusTag, v.Verdict) : (Item.Entry.Status, Item.Entry.StatusTag, Item.Entry.FileVerdict);
            return status is { } s && CompatWords.Status(s, tag, verdict, target) is { } words
                ? (CatalogItemViewModel.StatusName(s, tag) + " · " + words).ToUpper(CultureInfo.CurrentCulture)
                : null;
        }
    }

    public string FavoriteText => IsFavorite ? Strings.Card_InFavorites : Strings.Card_AddFavorite;

    partial void OnIsFavoriteChanged(bool value) => OnPropertyChanged(nameof(FavoriteText));

    /// <summary>Первая цифра: установленная версия, иначе версия для цели.</summary>
    public string StatVersion => Item?.Entry.InstalledVersion ?? TargetVersionText ?? "—";

    public string StatVersionLabel => Item?.Entry.InstalledVersion is not null ? Strings.Card_StatInstalled : Strings.Card_StatForTarget;

    /// <summary>Вторая цифра: загрузки кратко (681K, 1.2M).</summary>
    public string StatDownloads => Item is { } i ? Compact(i.Entry.Package.DownloadCount) : "—";

    public string StatDownloadsLabel => Strings.Card_StatDownloads;

    /// <summary>Третья ячейка словами (FR-32a): для какого Rhino сделан дистрибутив и система.</summary>
    public string StatCompat => SelectedVersion?.Best?.Tag is { } tag ? CompatWords.Rhino(tag) : "—";

    public string StatCompatLabel => SelectedVersion?.Best?.Tag is { } tag ? CompatWords.Os(tag) : Strings.Status_NoFilter.ToLower(CultureInfo.CurrentCulture);

    /// <summary>Главная кнопка: «Установить» (не установлен), «Переустановить» (выбрана установленная версия) или «Сменить на эту версию».</summary>
    public bool ShowInstall => Item?.Entry.InstalledVersion is null;

    public bool ShowChangeVersion => Item?.Entry.InstalledVersion is not null && !ShowReinstall;

    internal static string Compact(long n) => n switch
    {
        >= 1_000_000 => (n / 1_000_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "M",
        >= 10_000 => (n / 1000).ToString(CultureInfo.InvariantCulture) + "K",
        _ => n.ToString("N0", CultureInfo.CurrentCulture),
    };

    private void RefreshPassport()
    {
        foreach (var name in new[] { nameof(StatVersion), nameof(StatVersionLabel), nameof(StatDownloads), nameof(StatCompat),
                     nameof(StatCompatLabel), nameof(StatusLine), nameof(ShowInstall), nameof(ShowChangeVersion), nameof(FavoriteText) })
            OnPropertyChanged(name);
    }
}
