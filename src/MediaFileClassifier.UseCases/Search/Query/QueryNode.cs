namespace MediaFileClassifier.UseCases.Search.Query;

/// <summary>
/// Where a part of the query text is: the first character and the number of characters, in the text that was parsed.
/// </summary>
/// <param name="Start">The index of the first character.</param>
/// <param name="Length">The number of characters.</param>
public readonly record struct QuerySpan(int Start, int Length)
{
    /// <summary>
    /// Gets the index just after the last character.
    /// </summary>
    public int End => Start + Length;
}

/// <summary>
/// One part of a parsed query (E09-S10): a node of its syntax tree. A query is a list of nodes that must all hold.
/// </summary>
/// <param name="Span">Where the node is in the text.</param>
/// <param name="Negated">Whether the node had a leading minus: the item must not match it.</param>
public abstract record QueryNode(QuerySpan Span, bool Negated);

/// <summary>
/// Plain text: a word, or an <c>"exact phrase"</c>. Text the parser didn't understand is a word too, as typed, and the
/// query has a <see cref="QueryHint"/> for it.
/// </summary>
/// <param name="Span">Where the node is in the text.</param>
/// <param name="Text">The word, or the phrase without its quotes.</param>
/// <param name="IsPhrase">Whether the text was quoted: its words must appear exactly, in that order.</param>
/// <param name="Negated">Whether the text had a leading minus.</param>
public sealed record TextNode(QuerySpan Span, string Text, bool IsPhrase, bool Negated) : QueryNode(Span, Negated);

/// <summary>
/// An operator: <c>field:value</c>, or <c>field:"value with spaces"</c>.
/// </summary>
/// <param name="Span">Where the node is in the text.</param>
/// <param name="Field">The field.</param>
/// <param name="Value">The value, without quotes.</param>
/// <param name="IsPhrase">Whether the value was quoted.</param>
/// <param name="Negated">Whether the operator had a leading minus.</param>
public sealed record FieldNode(QuerySpan Span, QueryField Field, string Value, bool IsPhrase, bool Negated) : QueryNode(Span, Negated);

/// <summary>
/// Why part of the query is searched as plain text, for a subtle hint in the search bar.
/// </summary>
public enum QueryHintKind
{
    /// <summary>
    /// <c>word:value</c> where the word isn't a field name.
    /// </summary>
    UnknownField,

    /// <summary>
    /// A field with nothing after the colon.
    /// </summary>
    EmptyValue,

    /// <summary>
    /// A value the field doesn't take, e.g. <c>type:banana</c> or <c>after:soon</c>.
    /// </summary>
    InvalidValue,

    /// <summary>
    /// A quote that isn't closed; the words after it are plain words.
    /// </summary>
    UnclosedQuote,

    /// <summary>
    /// A minus on a field that can't be excluded (<c>-folder:</c>, <c>-collection:</c>).
    /// </summary>
    NegationNotSupported,

    /// <summary>
    /// A folder or collection name that the open library doesn't have.
    /// </summary>
    NotFound,

    /// <summary>
    /// The field's filter isn't available now, e.g. no library is open.
    /// </summary>
    Unavailable,

    /// <summary>
    /// Operators that contradict each other, e.g. <c>type:video -type:video</c>; they are ignored.
    /// </summary>
    Contradiction,
}

/// <summary>
/// A part of the query that is searched as plain text or ignored, and why.
/// </summary>
/// <param name="Span">Where it is in the text.</param>
/// <param name="Kind">Why.</param>
public sealed record QueryHint(QuerySpan Span, QueryHintKind Kind);

/// <summary>
/// The syntax tree of a search query (E09-S10-T01).
/// </summary>
/// <param name="Text">The text that was parsed; every span points into it.</param>
/// <param name="Nodes">The parts, in order.</param>
/// <param name="Hints">The parts searched as plain text because the parser didn't understand them.</param>
public sealed record ParsedQuery(string Text, IReadOnlyList<QueryNode> Nodes, IReadOnlyList<QueryHint> Hints)
{
    /// <summary>
    /// Gets the query with no text.
    /// </summary>
    public static ParsedQuery Empty { get; } = new(string.Empty, [], []);

    /// <summary>
    /// Gets a value indicating whether the query has any operator, phrase or negation, i.e. isn't just plain words.
    /// </summary>
    public bool HasSyntax => Nodes.Any(node => node is FieldNode || node is TextNode { IsPhrase: true } || node.Negated);
}
