using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace YakUI.App.ViewModels;

/// <summary>Ряд плиток экрана «Установленные» (макет G, раздел 6).</summary>
public sealed record InstalledTileRow(int Index, IReadOnlyList<InstalledRowViewModel> Items);

/// <summary>«Установленные» плитками и списком (макет G, раздел 6): те же правила, что у каталога (FR-110a).</summary>
public sealed partial class InstalledViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTiles), nameof(IsList))]
    private CatalogViewMode _viewMode = CatalogViewMode.Tiles;

    // Кнопки вида — радиокнопки (выбранную щелчком не снять); снятие отметки с другой кнопки ничего не меняет.
    public bool IsTiles
    {
        get => ViewMode == CatalogViewMode.Tiles;
        set
        {
            if (value)
                ViewMode = CatalogViewMode.Tiles;
        }
    }

    public bool IsList
    {
        get => ViewMode == CatalogViewMode.List;
        set
        {
            if (value)
                ViewMode = CatalogViewMode.List;
        }
    }

    [RelayCommand]
    private void ShowTiles() => ViewMode = CatalogViewMode.Tiles;

    [RelayCommand]
    private void ShowList() => ViewMode = CatalogViewMode.List;
}
