namespace MediaFileClassifier.Domain.Text;

/// <summary>
/// How a segment of a word diff relates the two texts.
/// </summary>
public enum DiffKind
{
    /// <summary>
    /// In both texts.
    /// </summary>
    Same,

    /// <summary>
    /// Only in the old text.
    /// </summary>
    Removed,

    /// <summary>
    /// Only in the new text.
    /// </summary>
    Inserted,
}

/// <summary>
/// A run of words with the same <see cref="DiffKind"/>.
/// </summary>
/// <param name="Text">The words, separated by single spaces.</param>
/// <param name="Kind">How they relate the two texts.</param>
public sealed record DiffSegment(string Text, DiffKind Kind);

/// <summary>
/// A word-level diff of two texts, for the re-analysis comparison (E08-S06-T01): the new text marks inserted words and
/// the old text removed ones, so colour is never the only cue (DNEW-20). Words compare exactly; whitespace only
/// separates them.
/// </summary>
public static class WordDiff
{
    /// <summary>
    /// Gets the largest number of word pairs the longest common subsequence is computed for. Longer texts (long
    /// transcripts) are shown as one removed and one inserted segment, which is still correct, only coarser.
    /// </summary>
    public const int MaxCells = 4_000_000;

    /// <summary>
    /// Compares two texts word by word.
    /// </summary>
    /// <param name="previous">The old text.</param>
    /// <param name="current">The new text.</param>
    /// <returns>The segments in reading order: same words once, removed words before the inserted ones that replace them.</returns>
    public static IReadOnlyList<DiffSegment> Compare(string previous, string current)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);

        var left = Split(previous);
        var right = Split(current);
        var words = new List<(string Word, DiffKind Kind)>();
        if ((long)left.Length * right.Length > MaxCells)
        {
            words.AddRange(left.Select(word => (word, DiffKind.Removed)));
            words.AddRange(right.Select(word => (word, DiffKind.Inserted)));
            return Merge(words);
        }

        // lengths[i, j] is the length of the longest common subsequence of left[i..] and right[j..].
        var lengths = new int[left.Length + 1, right.Length + 1];
        for (var i = left.Length - 1; i >= 0; i--)
        {
            for (var j = right.Length - 1; j >= 0; j--)
            {
                lengths[i, j] = string.Equals(left[i], right[j], StringComparison.Ordinal)
                    ? lengths[i + 1, j + 1] + 1
                    : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
            }
        }

        int x = 0, y = 0;
        while (x < left.Length && y < right.Length)
        {
            if (string.Equals(left[x], right[y], StringComparison.Ordinal))
            {
                words.Add((left[x++], DiffKind.Same));
                y++;
            }
            else if (lengths[x + 1, y] >= lengths[x, y + 1])
            {
                words.Add((left[x++], DiffKind.Removed));
            }
            else
            {
                words.Add((right[y++], DiffKind.Inserted));
            }
        }

        words.AddRange(left.Skip(x).Select(word => (word, DiffKind.Removed)));
        words.AddRange(right.Skip(y).Select(word => (word, DiffKind.Inserted)));
        return Merge(words);
    }

    private static string[] Split(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static List<DiffSegment> Merge(List<(string Word, DiffKind Kind)> words)
    {
        var segments = new List<DiffSegment>();
        foreach (var group in words.GroupAdjacentBy(word => word.Kind))
        {
            segments.Add(new DiffSegment(string.Join(' ', group.Select(word => word.Word)), group[0].Kind));
        }

        return segments;
    }

    private static IEnumerable<List<T>> GroupAdjacentBy<T, TKey>(this IEnumerable<T> source, Func<T, TKey> key)
    {
        List<T>? group = null;
        foreach (var item in source)
        {
            if (group is not null && !EqualityComparer<TKey>.Default.Equals(key(group[0]), key(item)))
            {
                yield return group;
                group = null;
            }

            (group ??= []).Add(item);
        }

        if (group is not null)
        {
            yield return group;
        }
    }
}
