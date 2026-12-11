using System.Text.RegularExpressions;
using MediaFileClassifier.UseCases.Search.Query;

namespace MediaFileClassifier.Ui.Search.Suggestions;

/// <summary>
/// The value of an operator the caret is in, such as <c>be</c> in <c>tag:be|</c> (E09-S07-T03, D775). The parser takes a
/// value it can't read, or none, as plain text, so this is a small check of the text before the caret instead.
/// </summary>
/// <param name="Field">The operator's field.</param>
/// <param name="ValueStart">Where the value starts, an opening quote included.</param>
/// <param name="ValueEnd">Where the value ends, a closing quote included.</param>
/// <param name="Prefix">The part of the value before the caret, without a quote.</param>
public readonly partial record struct OperatorValue(QueryField Field, int ValueStart, int ValueEnd, string Prefix)
{
    /// <summary>
    /// Finds the operator value the caret is in.
    /// </summary>
    /// <param name="text">The box text.</param>
    /// <param name="caret">The caret's index, between 0 and the length of <paramref name="text"/>.</param>
    /// <returns>The value, or <see langword="null"/> when the caret isn't in the value of an operator that has values to offer.</returns>
    public static OperatorValue? Find(string text, int caret)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (caret < 0 || caret > text.Length)
        {
            return null;
        }

        var match = Before().Match(text[..caret]);
        if (!match.Success || !QueryFields.TryParse(match.Groups["name"].Value, out var field) || !HasValues(field))
        {
            return null;
        }

        var value = match.Groups["value"];
        var quoted = value.Value.StartsWith('"');
        var end = caret;
        if (quoted)
        {
            var close = text.IndexOf('"', caret);
            end = close < 0 ? caret : close + 1;
        }
        else
        {
            while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] != '"')
            {
                end++;
            }
        }

        return new OperatorValue(field, value.Index, end, quoted ? value.Value[1..] : value.Value);
    }

    /// <summary>
    /// Tells whether an operator offers values; the text and date operators don't.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <returns>Whether it does.</returns>
    public static bool HasValues(QueryField field) =>
        field is QueryField.Tag or QueryField.Collection or QueryField.Type or QueryField.Format or QueryField.Folder or QueryField.Favorite;

    [GeneratedRegex("(?<!\\S)-?(?<name>[A-Za-z]+):(?<value>\"[^\"]*|[^\\s\"]*)$")]
    private static partial Regex Before();
}
