using Avalonia;
using Avalonia.Controls;

namespace MediaFileClassifier.Ui.Controls;

/// <summary>
/// A text with the search terms that matched it highlighted (E09-S06): the "Why it matched" card and the Transcript
/// tab use it. Set <see cref="Source"/> and <see cref="Terms"/>; the matching is <see cref="Domain.Text.TermHighlighter"/>.
/// For text the user can select, use <see cref="SelectableHighlightedText"/>.
/// </summary>
public sealed class HighlightedText : TextBlock
{
    /// <summary>
    /// Defines the <see cref="Source"/> property.
    /// </summary>
    public static readonly StyledProperty<string?> SourceProperty =
        AvaloniaProperty.Register<HighlightedText, string?>(nameof(Source));

    /// <summary>
    /// Defines the <see cref="Terms"/> property.
    /// </summary>
    public static readonly StyledProperty<IEnumerable<string>?> TermsProperty =
        AvaloniaProperty.Register<HighlightedText, IEnumerable<string>?>(nameof(Terms));

    static HighlightedText()
    {
        SourceProperty.Changed.AddClassHandler<HighlightedText>((text, _) => text.Rebuild());
        TermsProperty.Changed.AddClassHandler<HighlightedText>((text, _) => text.Rebuild());
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="HighlightedText"/> class.
    /// </summary>
    public HighlightedText()
    {
        ActualThemeVariantChanged += (_, _) => Rebuild();
    }

    /// <summary>
    /// Gets or sets the text to show.
    /// </summary>
    public string? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <summary>
    /// Gets or sets the terms to highlight.
    /// </summary>
    public IEnumerable<string>? Terms
    {
        get => GetValue(TermsProperty);
        set => SetValue(TermsProperty, value);
    }

    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(TextBlock);

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Rebuild();
    }

    private void Rebuild() => HighlightedRuns.Rebuild(this, Source, Terms);
}
