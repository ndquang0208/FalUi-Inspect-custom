using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace FlaUInspect.Core.Converters;

public class IndentConverter : IValueConverter {

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) {
        int depth = value is int i && i > 0 ? i : 0;
        return new Thickness(depth * 16, 0, 0, 0);
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) {
        throw new NotSupportedException();
    }
}