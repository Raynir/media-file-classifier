using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using MediaFileClassifier.Ui.Dashboard;

namespace MediaFileClassifier.Ui.Controls;

/// <summary>
/// One bar split into coloured parts, e.g. the media types of the library (D1362). The labels next to it name the parts,
/// so it isn't in the tab order and screen readers skip it; a click on a part opens the same as its label.
/// </summary>
public sealed class StackedBar : Control
{
    /// <summary>
    /// Defines the <see cref="Parts"/> property.
    /// </summary>
    public static readonly StyledProperty<IReadOnlyList<DashboardLine>?> PartsProperty =
        AvaloniaProperty.Register<StackedBar, IReadOnlyList<DashboardLine>?>(nameof(Parts));

    /// <summary>
    /// Defines the <see cref="ImagesBrush"/> property.
    /// </summary>
    public static readonly StyledProperty<IBrush?> ImagesBrushProperty = AvaloniaProperty.Register<StackedBar, IBrush?>(nameof(ImagesBrush));

    /// <summary>
    /// Defines the <see cref="AnimatedBrush"/> property.
    /// </summary>
    public static readonly StyledProperty<IBrush?> AnimatedBrushProperty = AvaloniaProperty.Register<StackedBar, IBrush?>(nameof(AnimatedBrush));

    /// <summary>
    /// Defines the <see cref="VideosBrush"/> property.
    /// </summary>
    public static readonly StyledProperty<IBrush?> VideosBrushProperty = AvaloniaProperty.Register<StackedBar, IBrush?>(nameof(VideosBrush));

    private const double Gap = 2;
    private const double MinPartWidth = 2;

    static StackedBar()
    {
        AffectsRender<StackedBar>(PartsProperty, ImagesBrushProperty, AnimatedBrushProperty, VideosBrushProperty);
    }

    /// <summary>
    /// Gets or sets the parts, from left to right.
    /// </summary>
    public IReadOnlyList<DashboardLine>? Parts
    {
        get => GetValue(PartsProperty);
        set => SetValue(PartsProperty, value);
    }

    /// <summary>
    /// Gets or sets the brush of images.
    /// </summary>
    public IBrush? ImagesBrush
    {
        get => GetValue(ImagesBrushProperty);
        set => SetValue(ImagesBrushProperty, value);
    }

    /// <summary>
    /// Gets or sets the brush of animated images.
    /// </summary>
    public IBrush? AnimatedBrush
    {
        get => GetValue(AnimatedBrushProperty);
        set => SetValue(AnimatedBrushProperty, value);
    }

    /// <summary>
    /// Gets or sets the brush of videos.
    /// </summary>
    public IBrush? VideosBrush
    {
        get => GetValue(VideosBrushProperty);
        set => SetValue(VideosBrushProperty, value);
    }

    /// <summary>
    /// Divides a bar into parts with gaps between them. Each part is wide enough to be seen, which the others pay for.
    /// </summary>
    /// <param name="width">The width of the bar.</param>
    /// <param name="shares">The size of each part, in any unit.</param>
    /// <returns>The left edge and the width of each part.</returns>
    public static IReadOnlyList<(double Left, double Width)> Divide(double width, IReadOnlyList<double> shares)
    {
        ArgumentNullException.ThrowIfNull(shares);

        var total = shares.Sum();
        var free = width - (Gap * (shares.Count - 1));
        if (shares.Count == 0 || total <= 0 || free <= 0)
        {
            return [];
        }

        // Narrow parts get their minimum first; the rest is divided among the others by their shares.
        var isNarrow = new bool[shares.Count];
        bool changed;
        do
        {
            changed = false;
            var left = free - (MinPartWidth * isNarrow.Count(narrow => narrow));
            var rest = shares.Where((_, i) => !isNarrow[i]).Sum();
            for (var i = 0; i < shares.Count; i++)
            {
                if (!isNarrow[i] && shares[i] / rest * left < MinPartWidth)
                {
                    isNarrow[i] = changed = true;
                }
            }
        }
        while (changed && isNarrow.Contains(false));

        var shared = free - (MinPartWidth * isNarrow.Count(narrow => narrow));
        var sum = shares.Where((_, i) => !isNarrow[i]).Sum();
        var parts = new List<(double Left, double Width)>(shares.Count);
        var x = 0.0;
        for (var i = 0; i < shares.Count; i++)
        {
            var part = isNarrow[i] ? MinPartWidth : shares[i] / sum * shared;
            parts.Add((x, part));
            x += part + Gap;
        }

        return parts;
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var bounds = new Rect(Bounds.Size);

        // So the gaps take clicks too.
        context.FillRectangle(Brushes.Transparent, bounds);
        if (Parts is not { } parts)
        {
            return;
        }

        var radius = Bounds.Height / 2;
        using var ends = context.PushClip(new RoundedRect(bounds, radius));
        foreach (var (part, (left, width)) in parts.Zip(Divide(Bounds.Width, [.. parts.Select(part => part.Share)])))
        {
            if (BrushOf(part.Color) is { } brush)
            {
                context.FillRectangle(brush, new Rect(left, 0, width, Bounds.Height));
            }
        }
    }

    /// <inheritdoc />
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerPressed(e);
        if (e.Handled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || PartAt(e.GetPosition(this).X) is not { } part)
        {
            return;
        }

        e.Handled = true;
        part.OpenCommand.Execute(null);
    }

    private DashboardLine? PartAt(double x)
    {
        if (Parts is not { } parts)
        {
            return null;
        }

        var places = Divide(Bounds.Width, [.. parts.Select(part => part.Share)]);
        for (var i = places.Count - 1; i >= 0; i--)
        {
            if (x >= places[i].Left)
            {
                return parts[i];
            }
        }

        return null;
    }

    private IBrush? BrushOf(ChartColor? color) => color switch
    {
        ChartColor.Images => ImagesBrush,
        ChartColor.Animated => AnimatedBrush,
        ChartColor.Videos => VideosBrush,
        _ => null,
    };
}
