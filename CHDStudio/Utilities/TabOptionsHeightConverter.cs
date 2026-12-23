using System.Globalization;
using Avalonia.Data.Converters;

namespace CHDStudio.Utilities;

/// <summary>
///     Converts a tab's available height into a bounded maximum height for an inline options
///     panel, leaving room for the fixed controls and file list.
/// </summary>
internal sealed class TabOptionsHeightConverter : IValueConverter
{
    private const double DefaultReserve = 230;
    private const double MinimumHeight = 20;
    private const double MaximumHeight = 460;

    /// <summary>Computes the options panel's maximum height from the tab content height.</summary>
    /// <param name="value">Available tab content height in device-independent pixels.</param>
    /// <param name="targetType">Target property type.</param>
    /// <param name="parameter">Optional reserve override in pixels.</param>
    /// <param name="culture">Formatting culture.</param>
    /// <returns>The bounded maximum height, in device-independent pixels.</returns>
    public object Convert(
        object? value,
        Type targetType,
        object? parameter,
        CultureInfo culture
    )
    {
        if (value is not double height || double.IsNaN(height) || height <= 0)
            return MaximumHeight;

        var reserve = DefaultReserve;
        if (
            parameter is string text
            && double.TryParse(
                text,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var parsed
            )
        )
        {
            reserve = parsed;
        }

        return Math.Clamp(height - reserve, MinimumHeight, MaximumHeight);
    }

    /// <summary>Not supported; the options-height binding is one-way.</summary>
    /// <param name="value">Target value.</param>
    /// <param name="targetType">Source property type.</param>
    /// <param name="parameter">Converter parameter.</param>
    /// <param name="culture">Formatting culture.</param>
    /// <returns>Never returns.</returns>
    /// <exception cref="NotSupportedException">Always thrown.</exception>
    public object ConvertBack(
        object? value,
        Type targetType,
        object? parameter,
        CultureInfo culture
    )
    {
        throw new NotSupportedException();
    }
}
