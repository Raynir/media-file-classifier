namespace MediaFileClassifier.Ui.ViewModels.Tags;

/// <summary>
/// Which tags the list shows, by where the items got them.
/// </summary>
public enum TagSourceFilter
{
    /// <summary>Every tag.</summary>
    All,

    /// <summary>Tags the AI gave at least one item.</summary>
    HasAi,

    /// <summary>Tags the user gave at least one item.</summary>
    HasYours,

    /// <summary>Tags only the AI gave.</summary>
    OnlyAi,

    /// <summary>Tags only the user gave.</summary>
    OnlyYours,

    /// <summary>Tags read from at least one file.</summary>
    FromFiles,
}

/// <summary>
/// The column the list is sorted by.
/// </summary>
public enum TagColumn
{
    /// <summary>The tag's name.</summary>
    Name,

    /// <summary>The number of items.</summary>
    Items,

    /// <summary>The number of items with the tag from the AI.</summary>
    Ai,

    /// <summary>The number of items with the tag from the user.</summary>
    Yours,

    /// <summary>The number of items with the tag from the file.</summary>
    File,
}

/// <summary>
/// The order of the list.
/// </summary>
/// <param name="Column">The column it is sorted by.</param>
/// <param name="Descending">Whether the largest or last comes first.</param>
public sealed record TagSort(TagColumn Column, bool Descending)
{
    /// <summary>
    /// Gets the default order: most used first.
    /// </summary>
    public static TagSort MostUsed { get; } = new(TagColumn.Items, Descending: true);

    /// <summary>
    /// Reads an order stored by <see cref="Store"/>.
    /// </summary>
    /// <param name="stored">The stored text.</param>
    /// <returns>The order; <see cref="MostUsed"/> when the text isn't one.</returns>
    public static TagSort Parse(string? stored)
    {
        var parts = stored?.Split(':');
        return parts is [var column, var direction] && Enum.TryParse<TagColumn>(column, out var parsed) && Enum.IsDefined(parsed)
            ? new TagSort(parsed, direction == "desc")
            : MostUsed;
    }

    /// <summary>
    /// Gets the text to store.
    /// </summary>
    /// <returns>The text.</returns>
    public string Store() => $"{Column}:{(Descending ? "desc" : "asc")}";
}

/// <summary>
/// An entry of the Source box.
/// </summary>
/// <param name="Value">The filter.</param>
/// <param name="Label">Its name.</param>
public sealed record TagSourceOption(TagSourceFilter Value, string Label)
{
    /// <inheritdoc />
    public override string ToString() => Label;
}

/// <summary>
/// An entry of the Sort box.
/// </summary>
/// <param name="Value">The order.</param>
/// <param name="Label">Its name.</param>
public sealed record TagSortOption(TagSort Value, string Label)
{
    /// <inheritdoc />
    public override string ToString() => Label;
}
