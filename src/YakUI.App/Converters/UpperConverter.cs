using System.Globalization;
using Avalonia.Data.Converters;

namespace YakUI.App.Converters;

/// <summary>Подписи-заголовки ЗАГЛАВНЫМИ (макет G, раздел 2): строка в верхнем регистре текущей культуры.</summary>
public sealed class UpperConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string s ? s.ToUpper(culture) : value;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
