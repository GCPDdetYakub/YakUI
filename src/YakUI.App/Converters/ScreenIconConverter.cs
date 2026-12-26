using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using YakUI.App.ViewModels;

namespace YakUI.App.Converters;

/// <summary>Значок раздела бокового меню (FR-110f, макет G): контур 24×24, линия 1,6.</summary>
public sealed class ScreenIconConverter : IValueConverter
{
    private static readonly Dictionary<ScreenKind, Geometry> Icons = new()
    {
        [ScreenKind.Catalog] = Geometry.Parse("M3,3 H10 V10 H3 Z M14,3 H21 V10 H14 Z M3,14 H10 V21 H3 Z M14,14 H21 V21 H14 Z"),
        [ScreenKind.Installed] = Geometry.Parse("M12,3 L20,7.5 L20,16.5 L12,21 L4,16.5 L4,7.5 Z M4,7.5 L12,12 L20,7.5 M12,12 L12,21"),
        [ScreenKind.Downloads] = Geometry.Parse("M12,4 L12,15 M7,10 L12,15 L17,10 M5,20 L19,20"),
        [ScreenKind.Journal] = Geometry.Parse("M3,12 L7,12 L10,5 L14,19 L17,12 L21,12"),
        [ScreenKind.Settings] = YakUI.App.Controls.LucideIcons.Settings, // FR-110h (12): Lucide settings
    };

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is ScreenKind kind && Icons.TryGetValue(kind, out var g) ? g : Icons[ScreenKind.Catalog];

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
