namespace MediaFileClassifier.Domain.Text;

/// <summary>
/// Cuts the part of a long text around the first place search terms matched it, for the "Why it matched" card
/// (E09-S06, D885).
/// </summary>
public static class MatchExcerpt
{
    /// <summary>
    /// The characters of context kept on each side of the first match.
    /// </summary>
    public const int Context = 60;

    /// <summary>
    /// Gets an excerpt of a text around its first match.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="terms">The terms that matched it.</param>
    /// <param name="context">The characters of context on each side.</param>
    /// <returns>The excerpt, with "…" where the text was cut, or <see langword="null"/> when no term matches.</returns>
    public static string? Around(string? text, IEnumerable<string>? terms, int context = Context)
    {
        var parts = TermHighlighter.Split(text, terms);
        var start = 0;
        TextPart? first = null;
        foreach (var part in parts)
        {
            if (part.IsMatch)
            {
                first = part;
                break;
            }

            start += part.Text.Length;
        }

        if (first is null || text is null)
        {
            return null;
        }

        var from = Math.Max(0, start - context);
        var to = Math.Min(text.Length, start + first.Text.Length + context);

        // Don't cut a word in half: move to the next space before the match, and back to the last one after it.
        if (from > 0)
        {
            var space = text.IndexOf(' ', from, start - from);
            from = space < 0 ? from : space + 1;
        }

        if (to < text.Length)
        {
            var space = text.LastIndexOf(' ', to - 1, to - (start + first.Text.Length));
            to = space < 0 ? to : space;
        }

        var excerpt = text[from..to].Trim().ReplaceLineEndings(" ");
        return $"{(from > 0 ? "…" : string.Empty)}{excerpt}{(to < text.Length ? "…" : string.Empty)}";
    }
}
