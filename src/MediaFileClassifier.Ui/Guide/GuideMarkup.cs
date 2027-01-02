using System.Text.RegularExpressions;

namespace MediaFileClassifier.Ui.Guide;

/// <summary>A piece of one line of a topic.</summary>
public abstract record GuideInline;

/// <summary>Plain or bold text.</summary>
/// <param name="Text">The words.</param>
/// <param name="Bold">Whether it is a label in bold.</param>
public sealed record GuideRun(string Text, bool Bold = false) : GuideInline;

/// <summary>A command's button, with its key tag.</summary>
/// <param name="CommandId">ID of the command.</param>
/// <param name="Markup">The source text, shown when no command has the ID.</param>
public sealed record GuideCommandButton(string CommandId, string Markup) : GuideInline;

/// <summary>Only a command's key tag.</summary>
/// <param name="CommandId">ID of the command.</param>
/// <param name="Markup">The source text, shown when no command has the ID.</param>
public sealed record GuideKeyTag(string CommandId, string Markup) : GuideInline;

/// <summary>A link to a topic, or to a heading of one.</summary>
/// <param name="TopicId">ID of the topic.</param>
/// <param name="Anchor">Anchor of the heading, or <see langword="null"/> for the top.</param>
/// <param name="Text">The link's text.</param>
public sealed record GuideTopicLink(string TopicId, string? Anchor, string Text) : GuideInline;

/// <summary>A link to a page of the Settings window.</summary>
/// <param name="Page">The page's name in lower case, e.g. <c>library</c>.</param>
/// <param name="Text">The link's text.</param>
public sealed record GuideSettingsLink(string Page, string Text) : GuideInline;

/// <summary>One block of a topic's body.</summary>
public abstract record GuideBlock;

/// <summary>A section's heading.</summary>
/// <param name="Inlines">The heading's text.</param>
/// <param name="Anchor">Name that links use, the same in every language.</param>
public sealed record GuideHeading(IReadOnlyList<GuideInline> Inlines, string? Anchor) : GuideBlock;

/// <summary>A paragraph.</summary>
/// <param name="Inlines">Its pieces.</param>
public sealed record GuideParagraph(IReadOnlyList<GuideInline> Inlines) : GuideBlock;

/// <summary>Steps or a bulleted list.</summary>
/// <param name="IsNumbered">Whether the items are numbered steps.</param>
/// <param name="Items">The items.</param>
public sealed record GuideList(bool IsNumbered, IReadOnlyList<IReadOnlyList<GuideInline>> Items) : GuideBlock;

/// <summary>A picture.</summary>
/// <param name="Name">Name within the topic.</param>
/// <param name="Caption">Text under the picture.</param>
/// <param name="Description">Description for screen readers, or empty.</param>
public sealed record GuidePicture(string Name, string Caption, string Description) : GuideBlock;

/// <summary>
/// Reads a topic's light markup (D1520), one block per line. Damaged markup is kept as plain text: reading never fails.
/// </summary>
public static partial class GuideMarkup
{
    /// <summary>Reads a topic's body.</summary>
    /// <param name="body">The body's text.</param>
    /// <returns>The blocks, in order.</returns>
    public static IReadOnlyList<GuideBlock> Parse(string? body)
    {
        var blocks = new List<GuideBlock>();
        var items = new List<IReadOnlyList<GuideInline>>();
        var numbered = false;

        void EndList()
        {
            if (items.Count > 0)
            {
                blocks.Add(new GuideList(numbered, [.. items]));
                items.Clear();
            }
        }

        foreach (var raw in (body ?? string.Empty).Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                EndList();
                continue;
            }

            var step = Step().Match(line);
            if (step.Success || line.StartsWith("- ", StringComparison.Ordinal))
            {
                if (items.Count > 0 && numbered != step.Success)
                {
                    EndList();
                }

                numbered = step.Success;
                items.Add(ParseLine(step.Success ? line[step.Length..] : line[2..]));
                continue;
            }

            EndList();
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                var heading = Heading().Match(line);
                var anchor = heading.Groups["anchor"];
                blocks.Add(new GuideHeading(ParseLine(heading.Groups["text"].Value), anchor.Success ? anchor.Value : null));
            }
            else if (Picture().Match(line) is { Success: true } picture)
            {
                blocks.Add(new GuidePicture(
                    picture.Groups["name"].Value,
                    picture.Groups["caption"].Value.Trim(),
                    picture.Groups["description"].Value.Trim()));
            }
            else
            {
                blocks.Add(new GuideParagraph(ParseLine(line)));
            }
        }

        EndList();
        return blocks;
    }

    /// <summary>Reads the bold labels, buttons, key tags and links of one line.</summary>
    /// <param name="line">The line without its block mark.</param>
    /// <returns>The pieces, in order.</returns>
    public static IReadOnlyList<GuideInline> ParseLine(string line)
    {
        var pieces = new List<GuideInline>();
        var end = 0;
        foreach (Match match in Inline().Matches(line))
        {
            if (match.Index > end)
            {
                pieces.Add(new GuideRun(line[end..match.Index]));
            }

            end = match.Index + match.Length;
            if (match.Groups["bold"] is { Success: true } bold)
            {
                // A button or link inside a bold label keeps working; only the words around it are bold.
                pieces.AddRange(ParseLine(bold.Value).Select(piece => piece is GuideRun run ? run with { Bold = true } : piece));
            }
            else if (match.Groups["command"] is { Success: true } command)
            {
                pieces.Add(new GuideCommandButton(command.Value, match.Value));
            }
            else if (match.Groups["key"] is { Success: true } key)
            {
                pieces.Add(new GuideKeyTag(key.Value, match.Value));
            }
            else if (match.Groups["topic"] is { Success: true } topic)
            {
                var anchor = match.Groups["anchor"];
                pieces.Add(new GuideTopicLink(topic.Value, anchor.Success ? anchor.Value : null, match.Groups["text"].Value));
            }
            else
            {
                pieces.Add(new GuideSettingsLink(match.Groups["settings"].Value, match.Groups["text"].Value));
            }
        }

        if (end < line.Length)
        {
            pieces.Add(new GuideRun(line[end..]));
        }

        return pieces;
    }

    [GeneratedRegex(@"^\d+\. ")]
    private static partial Regex Step();

    [GeneratedRegex(@"^## (?<text>.*?)(\s*\{#(?<anchor>[a-z0-9-]+)\})?$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^\{picture:(?<name>[a-z0-9-]+)\|(?<caption>[^{}|]*)(\|(?<description>[^{}|]*))?\}$")]
    private static partial Regex Picture();

    [GeneratedRegex(
        @"\*\*(?<bold>(?!\s)[^*]+?)\*\*"
        + @"|\{command:(?<command>[A-Za-z0-9.-]+)\}"
        + @"|\{key:(?<key>[A-Za-z0-9.-]+)\}"
        + @"|\{topic:(?<topic>[a-z0-9-]+)(#(?<anchor>[a-z0-9-]+))?\|(?<text>[^{}|]+)\}"
        + @"|\{settings:(?<settings>[a-z]+)\|(?<text>[^{}|]+)\}")]
    private static partial Regex Inline();
}
