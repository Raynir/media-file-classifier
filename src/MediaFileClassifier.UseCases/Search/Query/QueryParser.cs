namespace MediaFileClassifier.UseCases.Search.Query;

/// <summary>
/// Parses search text with operators (E09-S10-T01) into a <see cref="ParsedQuery"/>. The parser is tolerant: it never
/// throws, and text it doesn't understand becomes plain words with a <see cref="QueryHint"/> saying why.
/// </summary>
/// <remarks>
/// <para>The syntax, parts separated by white space:</para>
/// <list type="bullet">
/// <item><c>word</c>: a plain word.</item>
/// <item><c>"exact phrase"</c>: words that must appear exactly, in that order.</item>
/// <item><c>-word</c>, <c>-"phrase"</c>, <c>-field:value</c>: the item must not match it.</item>
/// <item><c>field:value</c> or <c>field:"value with spaces"</c>, with the fields of <see cref="QueryField"/>. Field
/// names ignore case.</item>
/// </list>
/// <para><c>word:value</c> where the word isn't a field is plain text with an <see cref="QueryHintKind.UnknownField"/>
/// hint, except when the part before the colon is one letter (<c>C:\Photos</c>) or has a character other than a letter
/// (<c>10:30</c>), or the value starts with <c>//</c> (<c>https://…</c>): those are ordinary text, with no hint.</para>
/// </remarks>
public static class QueryParser
{
    /// <summary>
    /// Parses search text.
    /// </summary>
    /// <param name="text">The text, or <see langword="null"/>.</param>
    /// <returns>The syntax tree; spans point into <paramref name="text"/>.</returns>
    public static ParsedQuery Parse(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return ParsedQuery.Empty;
        }

        var parser = new State(text);
        parser.Run();
        return new ParsedQuery(text, parser.Nodes, parser.Hints);
    }

    private static string Collapse(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private sealed class State(string text)
    {
        private int position;

        public List<QueryNode> Nodes { get; } = [];

        public List<QueryHint> Hints { get; } = [];

        public void Run()
        {
            while (position < text.Length)
            {
                if (char.IsWhiteSpace(text[position]))
                {
                    position++;
                    continue;
                }

                ReadPart();
            }
        }

        private void ReadPart()
        {
            var start = position;
            var negated = text[start] == '-' && start + 1 < text.Length && (char.IsLetter(text[start + 1]) || text[start + 1] == '"');
            var body = negated ? start + 1 : start;

            if (text[body] == '"')
            {
                ReadPhrase(start, body, negated);
                return;
            }

            var nameEnd = body;
            while (nameEnd < text.Length && char.IsLetter(text[nameEnd]))
            {
                nameEnd++;
            }

            // One letter before the colon is a drive (C:\Photos), not a field.
            if (nameEnd - body > 1 && nameEnd < text.Length && text[nameEnd] == ':')
            {
                ReadOperator(start, text[body..nameEnd], nameEnd + 1, negated);
                return;
            }

            var end = WordEnd(body);
            Nodes.Add(new TextNode(new QuerySpan(start, end - start), text[body..end], IsPhrase: false, negated));
            position = end;
        }

        private void ReadPhrase(int start, int quote, bool negated)
        {
            var close = text.IndexOf('"', quote + 1);
            if (close < 0)
            {
                Unclosed(start, quote, negated);
                return;
            }

            var phrase = Collapse(text[(quote + 1)..close]);
            if (phrase.Length > 0)
            {
                Nodes.Add(new TextNode(new QuerySpan(start, close + 1 - start), phrase, IsPhrase: true, negated));
            }

            position = close + 1;
        }

        private void ReadOperator(int start, string name, int valueStart, bool negated)
        {
            if (!QueryFields.TryParse(name, out var field))
            {
                var end = WordEnd(valueStart);
                var looksLikeAddress = text.AsSpan(valueStart, end - valueStart).StartsWith("//", StringComparison.Ordinal);
                Plain(start, end, looksLikeAddress ? null : QueryHintKind.UnknownField);
                return;
            }

            string value;
            bool quoted;
            int valueEnd;
            if (valueStart < text.Length && text[valueStart] == '"')
            {
                var close = text.IndexOf('"', valueStart + 1);
                if (close < 0)
                {
                    Unclosed(start, valueStart, negated);
                    return;
                }

                (value, quoted, valueEnd) = (Collapse(text[(valueStart + 1)..close]), true, close + 1);
            }
            else
            {
                valueEnd = WordEnd(valueStart);
                (value, quoted) = (text[valueStart..valueEnd], false);
            }

            var hint = Check(field, value, negated);
            if (hint is not null)
            {
                Plain(start, valueEnd, hint);
                return;
            }

            Nodes.Add(new FieldNode(new QuerySpan(start, valueEnd - start), field, value, quoted, negated));
            position = valueEnd;
        }

        private static QueryHintKind? Check(QueryField field, string value, bool negated)
        {
            if (value.Length == 0)
            {
                return QueryHintKind.EmptyValue;
            }

            if (negated && !QueryFields.CanNegate(field))
            {
                return QueryHintKind.NegationNotSupported;
            }

            var valid = field switch
            {
                QueryField.Type => QueryValues.TryParseType(value, out _),
                QueryField.Favorite => QueryValues.TryParseYesNo(value, out _),
                QueryField.After or QueryField.Before => QueryValues.TryParsePeriod(value, out _, out _),
                _ => true,
            };
            return valid ? null : QueryHintKind.InvalidValue;
        }

        // The part as typed becomes a plain word, with a hint if there's a reason to show one.
        private void Plain(int start, int end, QueryHintKind? hint)
        {
            var span = new QuerySpan(start, end - start);
            Nodes.Add(new TextNode(span, text[start..end], IsPhrase: false, Negated: false));
            if (hint is { } kind)
            {
                Hints.Add(new QueryHint(span, kind));
            }

            position = end;
        }

        // An unclosed quote: the words after it, to the end of the text, are plain words.
        private void Unclosed(int start, int quote, bool negated)
        {
            Hints.Add(new QueryHint(new QuerySpan(start, text.Length - start), QueryHintKind.UnclosedQuote));
            position = quote + 1;
            if (negated)
            {
                // The words of an excluded phrase that isn't closed yet must not turn into required words.
                position = text.Length;
                return;
            }

            while (position < text.Length)
            {
                if (char.IsWhiteSpace(text[position]))
                {
                    position++;
                    continue;
                }

                var end = WordEnd(position);
                Nodes.Add(new TextNode(new QuerySpan(position, end - position), text[position..end], IsPhrase: false, Negated: false));
                position = end;
            }
        }

        private int WordEnd(int from)
        {
            var end = from;
            while (end < text.Length && !char.IsWhiteSpace(text[end]))
            {
                end++;
            }

            return end;
        }
    }
}
