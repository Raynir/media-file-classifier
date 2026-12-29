using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.History;

namespace MediaFileClassifier.Domain.Metadata.CustomFields;

/// <summary>
/// The definition of a custom field of the library (E07-S06). A deleted one keeps its row while the edit history can
/// bring it back and needs its name.
/// </summary>
public sealed class CustomField
{
    /// <summary>
    /// Gets the field's ID.
    /// </summary>
    public required Id<CustomField> Id { get; init; }

    /// <summary>
    /// Gets the name, unique among the fields that aren't deleted, ignoring case.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Gets the name as it's compared.
    /// </summary>
    public string NameKey
    {
        get => KeyOf(Name);
        private init => _ = value;
    }

    /// <summary>
    /// Gets the type of its values.
    /// </summary>
    public required CustomFieldType Type { get; init; }

    /// <summary>
    /// Gets the place among the fields, in the editor, the filters and the Sort menu.
    /// </summary>
    public int Position { get; init; }

    /// <summary>
    /// Gets the unit shown after a number.
    /// </summary>
    public string? Unit { get; init; }

    /// <summary>
    /// Gets when it was added.
    /// </summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// Gets when it was deleted, or <see langword="null"/>.
    /// </summary>
    public DateTimeOffset? DeletedAt { get; init; }

    /// <summary>
    /// Gets the operation that deleted it. The log has no entry of it when no item had a value.
    /// </summary>
    public Id<MetadataOperation>? DeletedBy { get; init; }

    /// <summary>
    /// Gets a name as names of fields and choices are compared: ignoring case, in every alphabet.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>The key.</returns>
    public static string KeyOf(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        return name.ToUpperInvariant();
    }
}

/// <summary>
/// One value a <see cref="CustomFieldType.Choice"/> field offers. Items point to it, so renaming it renames it everywhere.
/// </summary>
public sealed class CustomFieldChoice
{
    /// <summary>
    /// Gets the choice's ID.
    /// </summary>
    public required Id<CustomFieldChoice> Id { get; init; }

    /// <summary>
    /// Gets the field.
    /// </summary>
    public required Id<CustomField> FieldId { get; init; }

    /// <summary>
    /// Gets the text, unique among the field's choices that aren't deleted, ignoring case.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Gets the name as it's compared.
    /// </summary>
    public string NameKey
    {
        get => CustomField.KeyOf(Name);
        private init => _ = value;
    }

    /// <summary>
    /// Gets the place in the list, which is also the sort order.
    /// </summary>
    public int Position { get; init; }

    /// <summary>
    /// Gets when it was deleted, or <see langword="null"/>.
    /// </summary>
    public DateTimeOffset? DeletedAt { get; init; }

    /// <summary>
    /// Gets the operation that deleted it.
    /// </summary>
    public Id<MetadataOperation>? DeletedBy { get; init; }
}
