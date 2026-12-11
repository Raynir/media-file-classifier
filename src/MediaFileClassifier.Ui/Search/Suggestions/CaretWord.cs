using MediaFileClassifier.UseCases.Search.Query;

namespace MediaFileClassifier.Ui.Search.Suggestions;

/// <summary>
/// The plain word the caret is in or right behind, which the suggestions match (E09-S07, D773).
/// </summary>
/// <param name="Start">Where the word starts in the box text.</param>
/// <param name="End">Where the word ends.</param>
/// <param name="Prefix">The part of the word before the caret.</param>
public readonly record struct CaretWord(int Start, int End, string Prefix)
{
    /// <summary>
    /// Finds the word under the caret.
    /// </summary>
    /// <param name="text">The box text.</param>
    /// <param name="caret">The caret's index, between 0 and the length of <paramref name="text"/>.</param>
    /// <returns>The word, or <see langword="null"/> when the caret is not in a plain word (in a phrase, an operator,
    /// a negated word, or between words).</returns>
    public static CaretWord? Find(string text, int caret)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0 || caret < 0 || caret > text.Length)
        {
            return null;
        }

        foreach (var node in QueryParser.Parse(text).Nodes)
        {
            if (node is TextNode { IsPhrase: false, Negated: false } word && word.Span.Start < caret && caret <= word.Span.End)
            {
                // The text of a phrase that isn't closed yet is not a word.
                if (word.Span.Start > 0 && text[word.Span.Start - 1] == '"')
                {
                    return null;
                }

                return new CaretWord(word.Span.Start, word.Span.End, text[word.Span.Start..caret]);
            }
        }

        return null;
    }
}
