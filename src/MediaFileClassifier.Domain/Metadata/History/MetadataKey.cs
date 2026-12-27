namespace MediaFileClassifier.Domain.Metadata.History;

/// <summary>
/// Names what a logged change is about: a descriptive field, a tag or a custom field. It's a string, so new kinds of
/// values need no change of the log's tables.
/// </summary>
public sealed record MetadataKey
{
    private const string FieldPrefix = "field:";
    private const string TagPrefix = "tag:";
    private const string CustomFieldPrefix = "custom:";

    private MetadataKey(string value) => Value = value;

    /// <summary>
    /// Gets the key of the one line without values that an item's first analysis leaves (D1165).
    /// </summary>
    public static MetadataKey FirstValues { get; } = new("first");

    /// <summary>
    /// Gets the stored text.
    /// </summary>
    public string Value { get; }

    /// <summary>
    /// Gets the descriptive field, or <see langword="null"/> for another kind of key.
    /// </summary>
    public DescriptiveField? Field =>
        Value.StartsWith(FieldPrefix, StringComparison.Ordinal) && Enum.TryParse<DescriptiveField>(Value.AsSpan(FieldPrefix.Length), out var name) ? name : null;

    /// <summary>
    /// Gets the tag, or <see langword="null"/> for another kind of key. The key ignores case, so this isn't the
    /// spelling the item had; the logged value has it.
    /// </summary>
    public TagName? Tag => Value.StartsWith(TagPrefix, StringComparison.Ordinal) ? TagName.From(Value[TagPrefix.Length..]) : null;

    /// <summary>
    /// Gets the ID of the custom field, or <see langword="null"/> for another kind of key.
    /// </summary>
    public Guid? CustomField =>
        Value.StartsWith(CustomFieldPrefix, StringComparison.Ordinal) && Guid.TryParse(Value.AsSpan(CustomFieldPrefix.Length), out var id) ? id : null;

    /// <summary>
    /// Creates the key of a descriptive field.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <returns>The key.</returns>
    public static MetadataKey Of(DescriptiveField field) => new(FieldPrefix + field);

    /// <summary>
    /// Creates the key of a tag, the same for every spelling that differs only in case.
    /// </summary>
    /// <param name="tag">The tag.</param>
    /// <returns>The key.</returns>
    public static MetadataKey Of(TagName tag)
    {
        ArgumentNullException.ThrowIfNull(tag);

        return new MetadataKey(TagPrefix + tag.Value.ToUpperInvariant());
    }

    /// <summary>
    /// Creates the key of a custom field.
    /// </summary>
    /// <param name="id">The field's ID.</param>
    /// <returns>The key.</returns>
    public static MetadataKey OfCustomField(Guid id) => new(CustomFieldPrefix + id.ToString("D"));

    /// <summary>
    /// Reads a stored key. A key this version doesn't know is kept as it is.
    /// </summary>
    /// <param name="value">The stored text.</param>
    /// <returns>The key.</returns>
    public static MetadataKey Parse(string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);

        return new MetadataKey(value);
    }

    /// <inheritdoc />
    public override string ToString() => Value;
}
