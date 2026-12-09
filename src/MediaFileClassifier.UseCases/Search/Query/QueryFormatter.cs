namespace MediaFileClassifier.UseCases.Search.Query;

/// <summary>
/// Writes query nodes back as search text (E09-S10), so filters set elsewhere can be shown as operators. The text parses
/// back to the same nodes, apart from their spans.
/// </summary>
public static class QueryFormatter
{
    /// <summary>
    /// Writes nodes as search text, separated by spaces.
    /// </summary>
    /// <param name="nodes">The nodes.</param>
    /// <returns>The text.</returns>
    public static string Format(IEnumerable<QueryNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        return string.Join(' ', nodes.Select(Format).Where(part => part.Length > 0));
    }

    /// <summary>
    /// Writes one node as search text.
    /// </summary>
    /// <param name="node">The node.</param>
    /// <returns>The text.</returns>
    public static string Format(QueryNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var minus = node.Negated ? "-" : string.Empty;
        return node switch
        {
            TextNode { IsPhrase: true } text => minus + Quote(text.Text),
            TextNode text => minus + text.Text,
            FieldNode field => $"{minus}{QueryFields.NameOf(field.Field)}:{(field.IsPhrase || NeedsQuotes(field.Value) ? Quote(field.Value) : field.Value)}",
            _ => throw new ArgumentException($"Unknown node {node.GetType().Name}.", nameof(node)),
        };
    }

    private static bool NeedsQuotes(string value) => value.Length == 0 || value[0] == '"' || value.Any(char.IsWhiteSpace);

    // The syntax has no escape for a quote inside quotes, so a quote in the value is dropped.
    private static string Quote(string value) => "\"" + value.Replace("\"", string.Empty, StringComparison.Ordinal) + "\"";
}
