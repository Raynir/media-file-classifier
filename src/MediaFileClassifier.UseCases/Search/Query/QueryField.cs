namespace MediaFileClassifier.UseCases.Search.Query;

/// <summary>
/// The fields a query operator can name (E09-S10): <c>field:value</c>.
/// </summary>
public enum QueryField
{
    /// <summary>
    /// <c>tag:</c>, a tag the item must have (<c>-tag:</c> excludes it).
    /// </summary>
    Tag,

    /// <summary>
    /// <c>type:</c>, the media type: image, animated or video.
    /// </summary>
    Type,

    /// <summary>
    /// <c>format:</c>, a file format by its ID or extension.
    /// </summary>
    Format,

    /// <summary>
    /// <c>folder:</c>, an indexed folder or a subfolder in it, by name or path, with everything inside.
    /// </summary>
    Folder,

    /// <summary>
    /// <c>collection:</c>, a collection by name, with its sub-collections.
    /// </summary>
    Collection,

    /// <summary>
    /// <c>favorite:</c>, yes or no.
    /// </summary>
    Favorite,

    /// <summary>
    /// <c>after:</c>, items dated after the whole period (a year, month or day).
    /// </summary>
    After,

    /// <summary>
    /// <c>before:</c>, items dated before the period starts.
    /// </summary>
    Before,

    /// <summary>
    /// <c>ocr:</c>, words matched in the text recognised in the picture only.
    /// </summary>
    Ocr,

    /// <summary>
    /// <c>filename:</c>, words matched in the file name only.
    /// </summary>
    FileName,

    /// <summary>
    /// <c>text:</c>, words matched in the descriptive text only: title, description, tags, transcript and other text.
    /// </summary>
    Text,
}

/// <summary>
/// The names of the <see cref="QueryField"/>s: one canonical name each, plus a few aliases. Names ignore case.
/// </summary>
public static class QueryFields
{
    private static readonly Dictionary<string, QueryField> ByName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["tag"] = QueryField.Tag,
        ["tags"] = QueryField.Tag,
        ["type"] = QueryField.Type,
        ["format"] = QueryField.Format,
        ["ext"] = QueryField.Format,
        ["folder"] = QueryField.Folder,
        ["collection"] = QueryField.Collection,
        ["favorite"] = QueryField.Favorite,
        ["fav"] = QueryField.Favorite,
        ["after"] = QueryField.After,
        ["before"] = QueryField.Before,
        ["ocr"] = QueryField.Ocr,
        ["filename"] = QueryField.FileName,
        ["file"] = QueryField.FileName,
        ["name"] = QueryField.FileName,
        ["text"] = QueryField.Text,
    };

    /// <summary>
    /// Finds the field a name stands for.
    /// </summary>
    /// <param name="name">The name, without the colon.</param>
    /// <param name="field">The field, when found.</param>
    /// <returns>Whether the name is a field's name or alias.</returns>
    public static bool TryParse(string name, out QueryField field) => ByName.TryGetValue(name, out field);

    /// <summary>
    /// Gets the canonical name of a field, the one the query text is written with.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <returns>The name, in lower case, without the colon.</returns>
    public static string NameOf(QueryField field) => field switch
    {
        QueryField.Tag => "tag",
        QueryField.Type => "type",
        QueryField.Format => "format",
        QueryField.Folder => "folder",
        QueryField.Collection => "collection",
        QueryField.Favorite => "favorite",
        QueryField.After => "after",
        QueryField.Before => "before",
        QueryField.Ocr => "ocr",
        QueryField.FileName => "filename",
        QueryField.Text => "text",
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
    };

    /// <summary>
    /// Gets a value indicating whether a field restricts where words match, rather than setting a filter.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <returns><see langword="true"/> for <c>ocr:</c>, <c>filename:</c> and <c>text:</c>.</returns>
    public static bool IsTextField(QueryField field) => field is QueryField.Ocr or QueryField.FileName or QueryField.Text;

    /// <summary>
    /// Gets a value indicating whether a field can be negated with a leading minus.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <returns><see langword="false"/> for <c>folder:</c> and <c>collection:</c>, which the filter panel can't exclude.</returns>
    public static bool CanNegate(QueryField field) => field is not (QueryField.Folder or QueryField.Collection);
}
