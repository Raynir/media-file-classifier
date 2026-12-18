using Avalonia;
using Avalonia.Controls;

namespace MediaFileClassifier.Ui.Controls;

/// <summary>
/// The selectable variant of <see cref="HighlightedText"/> (E09-S06), for text the user may copy, such as a transcript
/// segment. It has the same <see cref="Source"/> and <see cref="Terms"/>.
/// </summary>
public sealed class SelectableHighlightedText : SelectableTextBlock
{
    /// <summary>
    /// Defines the <see cref="Source"/> property.
    /// </summary>
    public static readonly StyledProperty<string?> SourceProperty =
        HighlightedText.SourceProperty.AddOwner<SelectableHighlightedText>();

    /// <summary>
    /// Defines the <see cref="Terms"/> property.
    /// </summary>
    public static readonly StyledProperty<IEnumerable<string>?> TermsProperty =
        HighlightedText.TermsProperty.AddOwner<SelectableHighlightedText>();

    static SelectableHighlightedText()
    {
        SourceProperty.Changed.AddClassHandler<SelectableHighlightedText>((text, _) => text.Rebuild());
        TermsProperty.Changed.AddClassHandler<SelectableHighlightedText>((text, _) => text.Rebuild());
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SelectableHighlightedText"/> class.
    /// </summary>
    public SelectableHighlightedText()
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
    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Rebuild();
    }

    private void Rebuild() => HighlightedRuns.Rebuild(this, Source, Terms);
}
