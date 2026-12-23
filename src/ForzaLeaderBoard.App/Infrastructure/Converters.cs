using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ForzaLeaderBoard.App.Infrastructure;

/// <summary>Base for one-way converters to Visibility. ConverterParameter="invert" flips the result.</summary>
public abstract class VisibilityConverter : IValueConverter
{
    protected abstract bool IsVisible(object value);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        IsVisible(value) != (parameter as string == "invert") ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>true → Visible.</summary>
public sealed class BoolToVisibilityConverter : VisibilityConverter
{
    protected override bool IsVisible(object value) => value is true;
}

/// <summary>Non-null / non-empty string / non-zero count → Visible.</summary>
public sealed class NotEmptyToVisibilityConverter : VisibilityConverter
{
    protected override bool IsVisible(object value) => value switch
    {
        string s => s.Length > 0,
        int i => i != 0,
        _ => value != null,
    };
}
