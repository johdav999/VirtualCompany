using System.Globalization;

namespace VirtualCompany.Mobile.Localization;

public sealed class MobileCodeLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string code) return string.Empty;
        return MobileTextExtension.Get($"Code_{code}", code);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
