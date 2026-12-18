namespace MediaFileClassifier.Domain.Text;

/// <summary>
/// A piece of a text, either matched by a search term or not.
/// </summary>
/// <param name="Text">The characters of the piece.</param>
/// <param name="IsMatch">Whether a search term matched them.</param>
public sealed record TextPart(string Text, bool IsMatch);

/// <summary>
/// Cuts a text into matched and unmatched parts for highlighting search terms (E09-S06). A term matches whole words
/// only (like <see cref="WordDiff"/>), ignoring case in every script with a simple case mapping, so a search for
/// "sun" does not light up "sunset" and "Пляж" finds "пляж". Overlapping and touching matches become one part.
/// </summary>
public static class TermHighlighter
{
    /// <summary>
    /// Splits a text at the places where terms match it.
    /// </summary>
    /// <param name="text">The text to cut.</param>
    /// <param name="terms">The terms to find; empty or blank ones are ignored.</param>
    /// <returns>Parts that join back into <paramref name="text"/>, none of them empty.</returns>
    public static IReadOnlyList<TextPart> Split(string? text, IEnumerable<string>? terms)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var ranges = new List<(int Start, int End)>();
        foreach (var term in terms ?? [])
        {
            var needle = term?.Trim();
            if (string.IsNullOrEmpty(needle))
            {
                continue;
            }

            var from = 0;
            while (from <= text.Length - needle.Length)
            {
                var at = text.IndexOf(needle, from, StringComparison.OrdinalIgnoreCase);
                if (at < 0)
                {
                    break;
                }

                if (IsWhole(text, at, needle.Length))
                {
                    ranges.Add((at, at + needle.Length));
                }

                from = at + 1;
            }
        }

        if (ranges.Count == 0)
        {
            return [new TextPart(text, false)];
        }

        ranges.Sort();
        var parts = new List<TextPart>();
        var position = 0;
        var (start, end) = ranges[0];
        foreach (var (nextStart, nextEnd) in ranges.Skip(1))
        {
            if (nextStart <= end)
            {
                end = Math.Max(end, nextEnd);
                continue;
            }

            Add(parts, text, position, start, end);
            position = end;
            (start, end) = (nextStart, nextEnd);
        }

        Add(parts, text, position, start, end);
        if (end < text.Length)
        {
            parts.Add(new TextPart(text[end..], false));
        }

        return parts;
    }

    private static void Add(List<TextPart> parts, string text, int position, int start, int end)
    {
        if (start > position)
        {
            parts.Add(new TextPart(text[position..start], false));
        }

        parts.Add(new TextPart(text[start..end], true));
    }

    private static bool IsWhole(string text, int at, int length)
    {
        var end = at + length;
        var startsOnWord = char.IsLetterOrDigit(text[at]);
        var endsOnWord = char.IsLetterOrDigit(text[end - 1]);
        return !(startsOnWord && at > 0 && char.IsLetterOrDigit(text[at - 1]))
            && !(endsOnWord && end < text.Length && char.IsLetterOrDigit(text[end]));
    }
}
