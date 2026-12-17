using System.Text;

namespace MediaFileClassifier.Ui.Controls;

/// <summary>
/// The kinds of block in <see cref="MarkdownDocument"/>.
/// </summary>
public enum MarkdownBlockKind
{
    /// <summary>A heading (<c># …</c> to <c>###### …</c>).</summary>
    Heading,

    /// <summary>A paragraph; lines that follow each other join into one.</summary>
    Paragraph,

    /// <summary>A list item (<c>- </c>, <c>* </c>, <c>+ </c> or <c>1. </c>).</summary>
    ListItem,

    /// <summary>A fenced code block, kept as written.</summary>
    Code,
}

/// <summary>
/// A block of <see cref="MarkdownDocument"/>.
/// </summary>
/// <param name="Kind">The kind.</param>
/// <param name="Spans">The text with its inline formatting.</param>
/// <param name="Level">The heading level (1 to 6), or the list nesting (0 for the outermost); 0 otherwise.</param>
/// <param name="Marker">A numbered item's number, e.g. <c>2.</c>; <see langword="null"/> for a bullet and other blocks.</param>
public sealed record MarkdownBlock(MarkdownBlockKind Kind, IReadOnlyList<MarkdownSpan> Spans, int Level = 0, string? Marker = null)
{
    /// <summary>
    /// Gets the block's plain text.
    /// </summary>
    public string Text => string.Concat(Spans.Select(span => span.Text));
}

/// <summary>
/// A piece of text with its inline formatting.
/// </summary>
/// <param name="Text">The text.</param>
/// <param name="Bold">Whether it's bold.</param>
/// <param name="Italic">Whether it's italic.</param>
/// <param name="Code">Whether it's code.</param>
/// <param name="Link">The address it links to, or <see langword="null"/>.</param>
public sealed record MarkdownSpan(string Text, bool Bold = false, bool Italic = false, bool Code = false, Uri? Link = null);

/// <summary>
/// The small part of Markdown that release notes use (E19-S05-T01): headings, paragraphs, bullet and numbered lists,
/// fenced code, <c>**bold**</c>, <c>*italic*</c>, <c>`code`</c> and <c>[links](https://…)</c>. Anything else shows as
/// plain text, so notes in any shape stay readable. Only http and https links are kept; others show as their text.
/// </summary>
public static class MarkdownDocument
{
    /// <summary>
    /// Splits Markdown into blocks.
    /// </summary>
    /// <param name="markdown">The Markdown.</param>
    /// <returns>The blocks in order.</returns>
    public static IReadOnlyList<MarkdownBlock> Parse(string? markdown)
    {
        var blocks = new List<MarkdownBlock>();
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return blocks;
        }

        var paragraph = new List<string>();
        StringBuilder? code = null;
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

        void FlushParagraph()
        {
            if (paragraph.Count > 0)
            {
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Paragraph, ParseInline(string.Join(' ', paragraph))));
                paragraph.Clear();
            }
        }

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                if (code is null)
                {
                    FlushParagraph();
                    code = new StringBuilder();
                }
                else
                {
                    blocks.Add(new MarkdownBlock(MarkdownBlockKind.Code, [new MarkdownSpan(code.ToString().TrimEnd('\n'), Code: true)]));
                    code = null;
                }

                continue;
            }

            if (code is not null)
            {
                code.Append(raw).Append('\n');
                continue;
            }

            if (trimmed.Length == 0 || IsRule(trimmed))
            {
                FlushParagraph();
                continue;
            }

            if (Heading(trimmed) is { } heading)
            {
                FlushParagraph();
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Heading, ParseInline(heading.Text), heading.Level));
                continue;
            }

            if (ListItem(line) is { } item)
            {
                FlushParagraph();
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.ListItem, ParseInline(item.Text), item.Level, item.Marker));
                continue;
            }

            // A line indented under a list item continues it.
            if (paragraph.Count == 0 && line.Length > trimmed.Length && blocks.Count > 0 && blocks[^1].Kind == MarkdownBlockKind.ListItem)
            {
                var last = blocks[^1];
                blocks[^1] = last with { Spans = [.. last.Spans, new MarkdownSpan(" "), .. ParseInline(trimmed)] };
                continue;
            }

            paragraph.Add(trimmed);
        }

        if (code is not null)
        {
            blocks.Add(new MarkdownBlock(MarkdownBlockKind.Code, [new MarkdownSpan(code.ToString().TrimEnd('\n'), Code: true)]));
        }

        FlushParagraph();
        return blocks;
    }

    /// <summary>
    /// Splits a line into spans by its inline formatting.
    /// </summary>
    /// <param name="text">The text of one block.</param>
    /// <returns>The spans; plain text where the formatting isn't recognised.</returns>
    public static IReadOnlyList<MarkdownSpan> ParseInline(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var spans = new List<MarkdownSpan>();
        Inline(text, bold: false, italic: false, spans);
        return Merge(spans);
    }

    private static void Inline(string text, bool bold, bool italic, List<MarkdownSpan> spans)
    {
        var plain = new StringBuilder();

        void Flush()
        {
            if (plain.Length > 0)
            {
                spans.Add(new MarkdownSpan(plain.ToString(), bold, italic));
                plain.Clear();
            }
        }

        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length && IsEscapable(text[i + 1]))
            {
                plain.Append(text[i + 1]);
                i += 2;
                continue;
            }

            if (c == '`' && text.IndexOf('`', i + 1) is var codeEnd && codeEnd > i + 1)
            {
                Flush();
                spans.Add(new MarkdownSpan(text[(i + 1)..codeEnd], bold, italic, Code: true));
                i = codeEnd + 1;
                continue;
            }

            if (c == '[' && Link(text, i) is { } link)
            {
                Flush();
                var inner = new List<MarkdownSpan>();
                Inline(link.Label, bold, italic, inner);
                spans.AddRange(inner.Select(span => link.Uri is null ? span : span with { Link = link.Uri }));
                i = link.End;
                continue;
            }

            if ((c == '*' || c == '_') && i + 1 < text.Length && text[i + 1] == c && Closing(text, i + 2, new string(c, 2)) is var boldEnd && boldEnd > i + 2)
            {
                Flush();
                Inline(text[(i + 2)..boldEnd], bold: true, italic, spans);
                i = boldEnd + 2;
                continue;
            }

            // Single underscores stay as they are: names like file_name are common in notes.
            if (c == '*' && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]) && Closing(text, i + 1, "*") is var italicEnd && italicEnd > i + 1)
            {
                Flush();
                Inline(text[(i + 1)..italicEnd], bold, italic: true, spans);
                i = italicEnd + 1;
                continue;
            }

            plain.Append(c);
            i++;
        }

        Flush();
    }

    private static int Closing(string text, int from, string marker)
    {
        var at = text.IndexOf(marker, from, StringComparison.Ordinal);
        return at > from && !char.IsWhiteSpace(text[at - 1]) ? at : -1;
    }

    private static (string Label, Uri? Uri, int End)? Link(string text, int start)
    {
        var close = text.IndexOf("](", start + 1, StringComparison.Ordinal);
        if (close < 0)
        {
            return null;
        }

        // The address may hold balanced parentheses, e.g. a wiki link or javascript:alert(1).
        var depth = 1;
        var end = close + 2;
        while (end < text.Length && depth > 0)
        {
            depth += text[end] == '(' ? 1 : text[end] == ')' ? -1 : 0;
            end++;
        }

        if (depth > 0)
        {
            return null;
        }

        end--;

        var address = text[(close + 2)..end].Trim();
        Uri? uri = Uri.TryCreate(address, UriKind.Absolute, out var parsed) && (parsed.Scheme == Uri.UriSchemeHttps || parsed.Scheme == Uri.UriSchemeHttp)
            ? parsed
            : null;
        return (text[(start + 1)..close], uri, end + 1);
    }

    private static (int Level, string Text)? Heading(string line)
    {
        var level = 0;
        while (level < line.Length && line[level] == '#')
        {
            level++;
        }

        return level is >= 1 and <= 6 && level < line.Length && line[level] == ' '
            ? (level, line[(level + 1)..].Trim().TrimEnd('#').TrimEnd())
            : null;
    }

    private static (int Level, string Text, string? Marker)? ListItem(string line)
    {
        var indent = line.Length - line.TrimStart().Length;
        var trimmed = line.TrimStart();
        var level = indent / 2;
        if (trimmed.Length > 2 && trimmed[0] is '-' or '*' or '+' && trimmed[1] == ' ')
        {
            return (level, trimmed[2..].Trim(), null);
        }

        var digits = 0;
        while (digits < trimmed.Length && char.IsAsciiDigit(trimmed[digits]))
        {
            digits++;
        }

        return digits is > 0 and < 4 && digits + 1 < trimmed.Length && trimmed[digits] is '.' or ')' && trimmed[digits + 1] == ' '
            ? (level, trimmed[(digits + 2)..].Trim(), trimmed[..(digits + 1)])
            : null;
    }

    private static bool IsRule(string line)
        => line.Length >= 3 && (line.All(c => c is '-' or ' ') || line.All(c => c is '*' or ' ') || line.All(c => c is '_' or ' '))
            && line.Count(c => c != ' ') >= 3;

    private static bool IsEscapable(char c) => "\\`*_[]()#+-.!".Contains(c, StringComparison.Ordinal);

    private static List<MarkdownSpan> Merge(List<MarkdownSpan> spans)
    {
        var merged = new List<MarkdownSpan>();
        foreach (var span in spans)
        {
            if (merged.Count > 0 && merged[^1] is var last && last with { Text = span.Text } == span)
            {
                merged[^1] = last with { Text = last.Text + span.Text };
            }
            else
            {
                merged.Add(span);
            }
        }

        return merged;
    }
}
