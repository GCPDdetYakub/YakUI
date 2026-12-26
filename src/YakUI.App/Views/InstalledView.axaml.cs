using Avalonia.Controls;
using YakUI.App.ViewModels;

namespace YakUI.App.Views;

/// <summary>
/// «Установленные» (FR-55b): панели «Package Manager» и «Сторонние» рядом, граница перетаскивается (доля запоминается);
/// в узком окне панели идут друг под другом.
/// </summary>
public partial class InstalledView : UserControl
{
    /// <summary>Уже этой ширины панели идут друг под другом.</summary>
    internal const double NarrowWidth = 900;

    private bool _narrow;
    private bool _laidOut;

    public InstalledView()
    {
        InitializeComponent();
        Panels.SizeChanged += (_, e) => Layout(e.NewSize.Width);
        PanelSplitter.DragCompleted += (_, _) =>
        {
            if (DataContext is not InstalledViewModel vm || _narrow)
                return;
            var left = Panels.ColumnDefinitions[0].ActualWidth;
            var right = Panels.ColumnDefinitions[2].ActualWidth;
            if (left + right > 0)
                vm.PackagesShare = left / (left + right);
            ApplyShare(vm.PackagesShare); // звёзды вместо пикселей: доля сохраняется при изменении окна
        };
        DataContextChanged += (_, _) =>
        {
            if (DataContext is InstalledViewModel vm && !_narrow)
                ApplyShare(vm.PackagesShare);
        };
    }

    /// <summary>Узкое окно — панели друг под другом (разделитель скрыт), широкое — рядом в запомненной доле.</summary>
    private void Layout(double width)
    {
        var narrow = width < NarrowWidth;
        if (_laidOut && narrow == _narrow)
            return;
        _laidOut = true;
        _narrow = narrow;
        if (narrow)
        {
            Panels.ColumnDefinitions = new ColumnDefinitions("*,0,0");
            Panels.RowDefinitions = new RowDefinitions("*,*");
            Grid.SetColumn(ThirdPartyPanel, 0);
            Grid.SetRow(ThirdPartyPanel, 1);
            ThirdPartyPanel.Margin = new Avalonia.Thickness(0, 16, 0, 0);
            PanelSplitter.IsVisible = false;
        }
        else
        {
            Panels.RowDefinitions = new RowDefinitions("*");
            Grid.SetColumn(ThirdPartyPanel, 2);
            Grid.SetRow(ThirdPartyPanel, 0);
            ThirdPartyPanel.Margin = default;
            PanelSplitter.IsVisible = true;
            ApplyShare((DataContext as InstalledViewModel)?.PackagesShare ?? 2.0 / 3);
        }
    }

    private void ApplyShare(double share) =>
        Panels.ColumnDefinitions = new ColumnDefinitions
        {
            new(share, GridUnitType.Star) { MinWidth = 280 },
            new(GridLength.Auto),
            new(1 - share, GridUnitType.Star) { MinWidth = 240 },
        };
}
