using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;

namespace MediaFileClassifier.Ui.Views.Details;

/// <summary>
/// Turns the resource key of an icon into the icon, for lists whose items name theirs.
/// </summary>
public sealed class IconKeyConverter : IValueConverter
{
    /// <summary>
    /// Gets the converter.
    /// </summary>
    public static IconKeyConverter Instance { get; } = new();

    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string key && Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out var icon) ? icon : null;

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
