using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using MediaFileClassifier.Domain.Text;

namespace MediaFileClassifier.Ui.Controls;

/// <summary>
/// Builds the runs of <see cref="HighlightedText"/> and <see cref="SelectableHighlightedText"/>: matched terms get the
/// <c>Brush.Highlight.Match</c> background and SemiBold, so colour is never the only cue (E09-S06).
/// </summary>
internal static class HighlightedRuns
{
    internal const string BrushKey = "Brush.Highlight.Match";

    internal static void Rebuild(TextBlock owner, string? text, IEnumerable<string>? terms)
    {
        var inlines = owner.Inlines ??= [];
        inlines.Clear();
        var highlight = owner.TryFindResource(BrushKey, owner.ActualThemeVariant, out var found) ? found as IBrush : null;
        foreach (var part in TermHighlighter.Split(text, terms))
        {
            var run = new Run(part.Text);
            if (part.IsMatch)
            {
                run.Background = highlight;
                run.FontWeight = FontWeight.SemiBold;
            }

            inlines.Add(run);
        }
    }
}
