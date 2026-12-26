using CommunityToolkit.Mvvm.ComponentModel;

namespace YakUI.App.ViewModels;

/// <summary>0.4.15 (FR-22): галочка группы «Rhino» — номер major-версии.</summary>
public sealed partial class RhinoFilterCheck(int major, bool isWip, bool isChecked) : ObservableObject
{
    public int Major { get; } = major;

    [ObservableProperty]
    private bool _isWip = isWip;

    public string Title => IsWip ? $"{Major} WIP" : Major.ToString(System.Globalization.CultureInfo.InvariantCulture);

    partial void OnIsWipChanged(bool value) => OnPropertyChanged(nameof(Title));

    [ObservableProperty]
    private bool _isChecked = isChecked;
}
