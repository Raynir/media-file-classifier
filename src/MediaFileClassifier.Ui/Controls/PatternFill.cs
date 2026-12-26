using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace MediaFileClassifier.Ui.Controls;

/// <summary>
/// How a <see cref="PatternFill"/> is filled.
/// </summary>
public enum FillPattern
{
    /// <summary>
    /// One colour.
    /// </summary>
    Solid,

    /// <summary>
    /// Diagonal stripes, with an outline.
    /// </summary>
    Stripes,

    /// <summary>
    /// Dots, with an outline.
    /// </summary>
    Dots,
}

/// <summary>
/// A rectangle filled with a pattern, so the parts of a bar and its legend can be told apart without colour (MFC-1203). It
/// says nothing to a screen reader: the text next to it does.
/// </summary>
public sealed class PatternFill : Control
{
    /// <summary>Defines the <see cref="Pattern"/> property.</summary>
    public static readonly StyledProperty<FillPattern> PatternProperty = AvaloniaProperty.Register<PatternFill, FillPattern>(nameof(Pattern));

    /// <summary>Defines the <see cref="Fill"/> property.</summary>
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<PatternFill, IBrush?>(nameof(Fill));

    private const double StripeWidth = 2;
    private const double StripeDistance = 7;
    private const double DotRadius = 1;
    private const double DotDistance = 4;

    static PatternFill() => AffectsRender<PatternFill>(PatternProperty, FillProperty);

    /// <summary>Gets or sets the pattern.</summary>
    public FillPattern Pattern
    {
        get => GetValue(PatternProperty);
        set => SetValue(PatternProperty, value);
    }

    /// <summary>Gets or sets the colour of the pattern; between its marks, what is behind shows.</summary>
    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var area = new Rect(Bounds.Size);
        if (Fill is not { } fill || area.Width <= 0 || area.Height <= 0)
        {
            return;
        }

        // Too narrow for a pattern: a filled sliver can at least be seen.
        if (Pattern == FillPattern.Solid || area.Width < 3)
        {
            context.FillRectangle(fill, area);
            return;
        }

        using (context.PushClip(area))
        {
            if (Pattern == FillPattern.Stripes)
            {
                DrawStripes(context, fill, area);
            }
            else
            {
                DrawDots(context, fill, area);
            }
        }

        context.DrawRectangle(new Pen(fill), area.Deflate(0.5));
    }

    // One geometry for all marks: a wide bar has hundreds of them.
    private static void DrawStripes(DrawingContext context, IBrush fill, Rect area)
    {
        var stripes = new StreamGeometry();
        using (var path = stripes.Open())
        {
            for (var x = -area.Height; x < area.Width; x += StripeDistance)
            {
                path.BeginFigure(new Point(x, area.Height), isFilled: false);
                path.LineTo(new Point(x + area.Height, 0));
                path.EndFigure(isClosed: false);
            }
        }

        context.DrawGeometry(null, new Pen(fill, StripeWidth), stripes);
    }

    private static void DrawDots(DrawingContext context, IBrush fill, Rect area)
    {
        var dots = new StreamGeometry();
        using (var path = dots.Open())
        {
            for (var y = DotDistance; y < area.Height - DotRadius; y += DotDistance)
            {
                for (var x = DotDistance; x < area.Width - DotRadius; x += DotDistance)
                {
                    path.BeginFigure(new Point(x - DotRadius, y - DotRadius), isFilled: true);
                    path.LineTo(new Point(x + DotRadius, y - DotRadius));
                    path.LineTo(new Point(x + DotRadius, y + DotRadius));
                    path.LineTo(new Point(x - DotRadius, y + DotRadius));
                    path.EndFigure(isClosed: true);
                }
            }
        }

        context.DrawGeometry(fill, null, dots);
    }
}
