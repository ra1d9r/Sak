using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Sak.UI.ViewModels;

/// <summary>Преобразователи для привязок.</summary>
public static class Converters
{
    /// <summary>Видимо, если значение задано (не <c>null</c> и не пустая строка).</summary>
    public static IValueConverter NotNullToVisible { get; } = new NotNullToVisibilityConverter();

    /// <summary>Логическое «не».</summary>
    public static IValueConverter Not { get; } = new NotConverter();

    private sealed class NotConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
    }

    private sealed class NotNullToVisibilityConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is null || value is string { Length: 0 } ? Visibility.Collapsed : Visibility.Visible;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
