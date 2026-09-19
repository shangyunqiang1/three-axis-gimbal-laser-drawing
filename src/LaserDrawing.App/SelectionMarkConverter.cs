using System.Globalization;
using System.Windows.Data;

namespace LaserDrawing.App;

/// <summary>
/// Reports whether a card is the currently selected item, so its template can carry the selected look.
/// Comparing references from the view keeps the card records untouched: a selection flag on a record would
/// have joined record equality, and a flag on a shared base is impossible because records cannot inherit
/// from a plain class.
/// </summary>
public sealed class SelectionMarkConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        values.Length == 2 && values[0] is not null && ReferenceEquals(values[0], values[1]);

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
