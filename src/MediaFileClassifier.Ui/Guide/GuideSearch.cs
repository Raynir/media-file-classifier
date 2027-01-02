using System.Globalization;

namespace MediaFileClassifier.Ui.Guide;

/// <summary>A topic the guide's search found.</summary>
/// <param name="TopicId">The topic.</param>
/// <param name="Title">Its title.</param>
/// <param name="Line">The line with the match.</param>
/// <param name="Heading">The heading the line is under, or empty for the start of the topic.</param>
/// <param name="Anchor">Anchor of that heading.</param>
public sealed record GuideSearchResult(string TopicId, string Title, string Line, string Heading, string? Anchor)
{
    /// <summary>Gets a value indicating whether the line is under a heading.</summary>
    public bool HasHeading => Heading.Length > 0;
}

/// <summary>
/// Search over titles, summaries and texts in the language shown (D1506). All words must occur in a topic. Topics
/// that match in the title come first, then those that match in a heading.
/// </summary>
public static class GuideSearch
{
    private const int LineBefore = 40;
    private const int LineLength = 120;

    /// <summary>Splits what the user typed into words.</summary>
    /// <param name="query">The search text.</param>
    /// <returns>The words.</returns>
    public static IReadOnlyList<string> Words(string? query)
        => [.. (query ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>Searches the topics.</summary>
    /// <param name="pages">The listed topics, in the list's order.</param>
    /// <param name="query">The search text.</param>
    /// <param name="commandLabel">A command's label by ID, or <see langword="null"/> for an unknown one.</param>
    /// <returns>The matching topics, best first.</returns>
    public static IReadOnlyList<GuideSearchResult> Find(
        IEnumerable<GuidePage> pages,
        string? query,
        Func<string, string?> commandLabel)
    {
        var words = Words(query);
        if (words.Count == 0)
        {
            return [];
        }

        var found = new List<(int Rank, GuideSearchResult Result)>();
        foreach (var page in pages)
        {
            var lines = Lines(page, commandLabel).ToList();
            if (!words.All(word => lines.Exists(line => Contains(line.Text, word))))
            {
                continue;
            }

            var rank = words.Any(word => Contains(page.Title, word)) ? 0
                : lines.Exists(line => line.IsHeading && words.Any(word => Contains(line.Text, word))) ? 1
                : 2;

            // The line with the most words, and in a heading match the heading itself; the title only if nothing else has one.
            var best = lines.Skip(1)
                .Where(line => words.Any(word => Contains(line.Text, word)))
                .OrderByDescending(line => line.IsHeading == (rank == 1))
                .ThenByDescending(line => words.Count(word => Contains(line.Text, word)))
                .FirstOrDefault() ?? new Line(page.Summary, string.Empty, null, false);
            found.Add((rank, new GuideSearchResult(page.Id, page.Title, Cut(best.Text, words), best.Heading, best.Anchor)));
        }

        return [.. found.OrderBy(entry => entry.Rank).Select(entry => entry.Result)];
    }

    /// <summary>The words of a line as the topic shows them.</summary>
    /// <param name="pieces">The line's pieces.</param>
    /// <param name="commandLabel">A command's label by ID.</param>
    /// <returns>The plain text.</returns>
    public static string PlainText(IEnumerable<GuideInline> pieces, Func<string, string?> commandLabel)
        => string.Concat(pieces.Select(piece => piece switch
        {
            GuideRun run => run.Text,
            GuideCommandButton button => commandLabel(button.CommandId) ?? button.Markup,
            GuideTopicLink link => link.Text,
            GuideSettingsLink link => link.Text,
            _ => string.Empty,
        }));

    private static bool Contains(string text, string word)
        => CultureInfo.CurrentCulture.CompareInfo.IndexOf(text, word, CompareOptions.IgnoreCase) >= 0;

    private static IEnumerable<Line> Lines(GuidePage page, Func<string, string?> commandLabel)
    {
        yield return new Line(page.Title, string.Empty, null, false);
        yield return new Line(page.Summary, string.Empty, null, false);
        var heading = string.Empty;
        string? anchor = null;
        foreach (var block in page.Blocks)
        {
            switch (block)
            {
                case GuideHeading section:
                    heading = PlainText(section.Inlines, commandLabel);
                    anchor = section.Anchor;
                    yield return new Line(heading, heading, anchor, true);
                    break;
                case GuideParagraph paragraph:
                    yield return new Line(PlainText(paragraph.Inlines, commandLabel), heading, anchor, false);
                    break;
                case GuideList list:
                    foreach (var item in list.Items)
                    {
                        yield return new Line(PlainText(item, commandLabel), heading, anchor, false);
                    }

                    break;
                case GuidePicture picture:
                    yield return new Line(picture.Caption, heading, anchor, false);
                    break;
            }
        }
    }

    private static string Cut(string line, IReadOnlyList<string> words)
    {
        if (line.Length <= LineLength)
        {
            return line;
        }

        var first = words
            .Select(word => CultureInfo.CurrentCulture.CompareInfo.IndexOf(line, word, CompareOptions.IgnoreCase))
            .Where(index => index >= 0)
            .DefaultIfEmpty(0)
            .Min();
        var start = Math.Max(0, first - LineBefore);
        if (start > 0)
        {
            var space = line.LastIndexOf(' ', start);
            start = space < 0 ? start : space + 1;
        }

        var length = Math.Min(LineLength, line.Length - start);
        return (start > 0 ? "…" : string.Empty) + line.Substring(start, length).Trim() + (start + length < line.Length ? "…" : string.Empty);
    }

    private sealed record Line(string Text, string Heading, string? Anchor, bool IsHeading);
}
