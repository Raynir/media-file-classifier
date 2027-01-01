using System.Globalization;
using System.Text;

namespace MediaFileClassifier.Ui.Commands.Palette;

/// <summary>
/// How well the typed text matches a palette entry.
/// </summary>
/// <param name="Score">Lower is better.</param>
/// <param name="Matched">Positions of the matched letters in the label, ascending.</param>
public sealed record PaletteMatch(int Score, IReadOnlyList<int> Matched);

/// <summary>
/// Matches the text typed in the command palette (E13-S09), ignoring case and accents. Each word must match, in any
/// order: at the start of the label, at the start of a word, inside a word, as letters in order, or in the menu's name.
/// </summary>
public static class PaletteMatcher
{
    private const int LabelStart = 0;
    private const int WordStart = 1;
    private const int Inside = 2;
    private const int InOrder = 3;
    private const int MenuName = 4;

    /// <summary>
    /// Matches an entry.
    /// </summary>
    /// <param name="query">The typed text.</param>
    /// <param name="label">The entry's label.</param>
    /// <param name="menu">The name of the entry's menu, which counts lowest.</param>
    /// <returns>The match, or <see langword="null"/> when a word doesn't match.</returns>
    public static PaletteMatch? Match(string query, string label, string menu = "")
    {
        var text = Fold(label);
        var group = Fold(menu);
        var matched = new SortedSet<int>();
        var score = 0;
        foreach (var word in Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var tier = MatchWord(word, text, matched);
            if (tier is null && group.Contains(word, StringComparison.Ordinal))
            {
                tier = MenuName;
            }

            if (tier is null)
            {
                return null;
            }

            score += tier.Value;
        }

        return new PaletteMatch(score, [.. matched]);
    }

    private static int? MatchWord(string word, string text, SortedSet<int> matched)
    {
        var first = text.IndexOf(word, StringComparison.Ordinal);
        if (first >= 0)
        {
            var at = first;
            while (at >= 0 && !StartsWord(text, at))
            {
                at = text.IndexOf(word, at + 1, StringComparison.Ordinal);
            }

            var start = at >= 0 ? at : first;
            matched.UnionWith(Enumerable.Range(start, word.Length));
            return start == 0 ? LabelStart : at >= 0 ? WordStart : Inside;
        }

        var positions = new List<int>(word.Length);
        var from = 0;
        foreach (var letter in word)
        {
            var at = text.IndexOf(letter, from);
            if (at < 0)
            {
                return null;
            }

            positions.Add(at);
            from = at + 1;
        }

        matched.UnionWith(positions);
        return InOrder;
    }

    private static bool StartsWord(string text, int at) => at == 0 || !char.IsLetterOrDigit(text[at - 1]);

    // One character for one character, so positions in the folded text are positions in the label.
    private static string Fold(string text)
        => string.Create(text.Length, text, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
            {
                var c = source[i];
                if (!char.IsSurrogate(c))
                {
                    var decomposed = c.ToString().Normalize(NormalizationForm.FormD);
                    if (CharUnicodeInfo.GetUnicodeCategory(decomposed[0]) != UnicodeCategory.NonSpacingMark)
                    {
                        c = decomposed[0];
                    }
                }

                span[i] = char.ToLowerInvariant(c);
            }
        });
}
