using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using MediaFileClassifier.Domain.Text;

namespace MediaFileClassifier.Ui.Controls;

/// <summary>
/// A text with word differences (E08-S06-T01): removed words are struck through and inserted ones underlined, so
/// colour is never the only cue.
/// </summary>
public sealed class DiffText : TextBlock
{
    /// <summary>
    /// Defines the <see cref="Segments"/> property.
    /// </summary>
    public static readonly StyledProperty<IReadOnlyList<DiffSegment>?> SegmentsProperty =
        AvaloniaProperty.Register<DiffText, IReadOnlyList<DiffSegment>?>(nameof(Segments));

    static DiffText()
    {
        SegmentsProperty.Changed.AddClassHandler<DiffText>((text, _) => text.Rebuild());
    }

    /// <summary>
    /// Gets or sets the text's segments.
    /// </summary>
    public IReadOnlyList<DiffSegment>? Segments
    {
        get => GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(TextBlock);

    private void Rebuild()
    {
        var inlines = Inlines ??= [];
        inlines.Clear();
        var first = true;
        foreach (var segment in Segments ?? [])
        {
            if (!first)
            {
                inlines.Add(new Run(" "));
            }

            first = false;
            var run = new Run(segment.Text);
            switch (segment.Kind)
            {
                case DiffKind.Removed:
                    run.TextDecorations = Avalonia.Media.TextDecorations.Strikethrough;
                    break;
                case DiffKind.Inserted:
                    run.TextDecorations = Avalonia.Media.TextDecorations.Underline;
                    run.FontWeight = FontWeight.SemiBold;
                    break;
            }

            inlines.Add(run);
        }
    }
}
