using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PcHeatMonitor.App.Ui;

/// <summary>Visible when the bound enum's name equals the parameter (or one of "A|B").</summary>
public sealed class EnumVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        parameter is string p && value is not null && p.Split('|').Contains(value.ToString()) ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Two-way: RadioButton.IsChecked ⇄ enum value named by the parameter.</summary>
public sealed class EnumBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value?.ToString() == parameter as string;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true && parameter is string p ? Enum.Parse(targetType, p) : Binding.DoNothing;
}

/// <summary>width = fraction (0–1) × available width; for score bars.</summary>
public sealed class FractionConverter : IMultiValueConverter
{
    public object Convert(object?[] values, Type targetType, object? parameter, CultureInfo culture) =>
        values is [double f, double w] && w > 0 ? Math.Max(0, Math.Min(1, f)) * w : 0.0;
    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>true → Collapsed, false → Visible.</summary>
public sealed class InverseBoolVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is true ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// Part cards per row (task 10): as many as fit at a minimum width (Simple 170 px, Detailed 210 px, plus the 12 px gap),
/// never more than there are cards, so every card has the same size and none is cut.
/// Values: available width, number of visible cards, Detailed (bool).
/// </summary>
public sealed class CardColumnsConverter : IMultiValueConverter
{
    public const double SimpleMin = 170, DetailedMin = 210, Gap = 12;

    public static int Columns(double width, int cards, bool detailed)
    {
        if (cards <= 0 || double.IsNaN(width) || width <= 0) return 1;
        var fit = (int)Math.Floor(width / ((detailed ? DetailedMin : SimpleMin) + Gap));
        fit = Math.Clamp(fit, 1, cards);
        // Balance the rows: 5 cards that fit 4 per row become 3 + 2, never 4 + 1 with one card left alone.
        var rows = (cards + fit - 1) / fit;
        return (cards + rows - 1) / rows;
    }

    public object Convert(object?[] values, Type targetType, object? parameter, CultureInfo culture) =>
        Columns(values.Length > 0 && values[0] is double w ? w : 0, values.Length > 1 && values[1] is int n ? n : 0, values.Length > 2 && values[2] is true);
    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}

/// <summary>Collapsed for null/empty strings (and false), visible otherwise.</summary>
public sealed class NotEmptyVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        string s => string.IsNullOrWhiteSpace(s) ? Visibility.Collapsed : Visibility.Visible,
        bool b => b ? Visibility.Visible : Visibility.Collapsed,
        null => Visibility.Collapsed,
        _ => Visibility.Visible,
    };
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
