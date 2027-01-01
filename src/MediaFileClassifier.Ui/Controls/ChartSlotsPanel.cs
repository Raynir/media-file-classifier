using Avalonia;
using Avalonia.Controls;

namespace MediaFileClassifier.Ui.Controls;

/// <summary>
/// Lays out one child per bar of a chart in equal slots from the left: at most <see cref="MaxSlotWidth"/> wide, with
/// <see cref="Gap"/> between. Panels of the same width and count line up, so the bars, the numbers above them and the
/// labels under them are three of these.
/// </summary>
public sealed class ChartSlotsPanel : Panel
{
    /// <summary>The widest a slot gets.</summary>
    public const double MaxSlotWidth = 48;

    /// <summary>The space between two slots.</summary>
    public const double Gap = 2;

    /// <summary>
    /// Defines the <see cref="Overflows"/> property.
    /// </summary>
    public static readonly StyledProperty<bool> OverflowsProperty = AvaloniaProperty.Register<ChartSlotsPanel, bool>(nameof(Overflows));

    /// <summary>
    /// Defines the <see cref="Thins"/> property.
    /// </summary>
    public static readonly StyledProperty<bool> ThinsProperty = AvaloniaProperty.Register<ChartSlotsPanel, bool>(nameof(Thins));

    // Between two labels that are left in.
    private const double LabelSpacing = 6;

    static ChartSlotsPanel()
    {
        AffectsMeasure<ChartSlotsPanel>(OverflowsProperty, ThinsProperty);
    }

    /// <summary>
    /// Gets or sets a value indicating whether a child may be wider than its slot, as a text is. Such children stand
    /// centred on their slot.
    /// </summary>
    public bool Overflows
    {
        get => GetValue(OverflowsProperty);
        set => SetValue(OverflowsProperty, value);
    }

    /// <summary>
    /// Gets or sets a value indicating whether evenly spaced children are left out where those that
    /// <see cref="Overflows"/> would overlap.
    /// </summary>
    public bool Thins
    {
        get => GetValue(ThinsProperty);
        set => SetValue(ThinsProperty, value);
    }

    /// <summary>
    /// Gets the width of a slot.
    /// </summary>
    /// <param name="width">The width of the chart.</param>
    /// <param name="count">The number of slots.</param>
    /// <returns>The width, never negative.</returns>
    public static double SlotWidth(double width, int count) =>
        count == 0 ? 0 : Math.Clamp((width - (Gap * (count - 1))) / count, 0, MaxSlotWidth);

    /// <summary>
    /// Gets how many slots one text takes: every so many of the texts show.
    /// </summary>
    /// <param name="textWidth">The widest text.</param>
    /// <param name="slot">The width of a slot.</param>
    /// <returns>1 when every text fits.</returns>
    public static int Step(double textWidth, double slot) =>
        // The text at an end is moved inward, by up to half of what it is wider than its slot.
        textWidth <= slot ? 1 : (int)Math.Ceiling((textWidth + ((textWidth - slot) / 2) + LabelSpacing) / (slot + Gap));

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
    {
        var count = Children.Count;
        var width = double.IsInfinity(availableSize.Width) ? count * (MaxSlotWidth + Gap) : availableSize.Width;
        var slot = SlotWidth(width, count);
        var height = 0.0;
        foreach (var child in Children)
        {
            child.Measure(new Size(Overflows ? double.PositiveInfinity : slot, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }

        return new Size(width, height);
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize)
    {
        var count = Children.Count;
        var slot = SlotWidth(finalSize.Width, count);
        var widest = Thins ? Children.Select(child => child.DesiredSize.Width).DefaultIfEmpty().Max() : 0;
        var step = Thins ? Step(widest, slot) : 1;
        for (var i = 0; i < count; i++)
        {
            var child = Children[i];
            var left = i * (slot + Gap);
            var width = slot;
            if (Overflows)
            {
                width = child.DesiredSize.Width;
                left = Math.Clamp(left + ((slot - width) / 2), 0, Math.Max(0, finalSize.Width - width));

                // Counted from the newest, which is the one to name.
                child.Opacity = (count - 1 - i) % step == 0 ? 1 : 0;
            }

            child.Arrange(new Rect(left, 0, width, finalSize.Height));
        }

        return finalSize;
    }
}
