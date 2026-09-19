using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace LaserDrawing.App;

/// <summary>
/// Formats a text field as a fixed-point number once the operator leaves it (or presses Enter), so the value is
/// always displayed with the agreed number of decimals. Text that does not parse as a finite number is left
/// untouched: the operator sees what they typed and the command that needs the value reports the problem.
/// </summary>
public static class DecimalField
{
    public static readonly DependencyProperty DecimalsProperty = DependencyProperty.RegisterAttached(
        "Decimals", typeof(int), typeof(DecimalField), new PropertyMetadata(0, OnDecimalsChanged));

    public static void SetDecimals(DependencyObject element, int value) => element.SetValue(DecimalsProperty, value);

    public static int GetDecimals(DependencyObject element) => (int)element.GetValue(DecimalsProperty);

    private static void OnDecimalsChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not TextBox box) return;
        var enabled = args.NewValue is int decimals && decimals > 0;
        if (enabled)
        {
            box.LostKeyboardFocus += OnCommitted;
            box.KeyDown += OnKeyDown;
        }
        else
        {
            box.LostKeyboardFocus -= OnCommitted;
            box.KeyDown -= OnKeyDown;
        }
    }

    private static void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox box) return;
        Format(box);
        e.Handled = true;
    }

    private static void OnCommitted(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox box) Format(box);
    }

    private static void Format(TextBox box)
    {
        var decimals = GetDecimals(box);
        if (decimals <= 0) return;
        if (!double.TryParse(box.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) ||
            !double.IsFinite(value))
            return;
        var formatted = value.ToString("F" + decimals, System.Globalization.CultureInfo.InvariantCulture);
        if (!string.Equals(box.Text, formatted, StringComparison.Ordinal)) box.Text = formatted;
    }
}
