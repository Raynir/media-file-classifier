using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace MediaFileClassifier.Ui.Views.Palette;

/// <summary>
/// A text with the letters a search matched in bold.
/// </summary>
public sealed class MatchedTextBlock : TextBlock
{
    /// <summary>
    /// The text.
    /// </summary>
    public static readonly StyledProperty<string?> SourceProperty =
        AvaloniaProperty.Register<MatchedTextBlock, string?>(nameof(Source));

    /// <summary>
    /// Positions of the matched letters, ascending.
    /// </summary>
    public static readonly StyledProperty<IReadOnlyList<int>?> MatchedProperty =
        AvaloniaProperty.Register<MatchedTextBlock, IReadOnlyList<int>?>(nameof(Matched));

    /// <summary>
    /// Gets or sets the text.
    /// </summary>
    public string? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <summary>
    /// Gets or sets the positions of the matched letters.
    /// </summary>
    public IReadOnlyList<int>? Matched
    {
        get => GetValue(MatchedProperty);
        set => SetValue(MatchedProperty, value);
    }

    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(TextBlock);

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty || change.Property == MatchedProperty)
        {
            Build();
        }
    }

    private void Build()
    {
        var text = Source ?? string.Empty;
        var bold = (Matched ?? []).ToHashSet();
        Inlines ??= [];
        Inlines.Clear();
        var start = 0;
        for (var i = 1; i <= text.Length; i++)
        {
            if (i < text.Length && bold.Contains(i) == bold.Contains(start))
            {
                continue;
            }

            var run = new Run(text[start..i]);
            if (bold.Contains(start))
            {
                run.FontWeight = FontWeight.Bold;
            }

            Inlines.Add(run);
            start = i;
        }
    }
}
