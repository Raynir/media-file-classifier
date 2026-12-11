namespace MediaFileClassifier.UseCases.Search.Suggestions;

/// <summary>
/// What the search suggestions match against (E09-S07, D773): the open library's tags, collections, indexed folders and
/// formats, loaded once in the background and matched in memory on each keystroke, because a query per keystroke is
/// too slow for short prefixes (294 ms for one letter on 10,000 items, against the 50 ms the popup has).
/// </summary>
/// <param name="Tags">The effective tags with their item counts, most used first, then A to Z.</param>
/// <param name="Collections">The collections in tree order (siblings A to Z), each with its path.</param>
/// <param name="Folders">The indexed folders, A to Z by path.</param>
/// <param name="Formats">The format IDs that can be searched, A to Z.</param>
public sealed record SuggestionData(
    IReadOnlyList<TagSource> Tags,
    IReadOnlyList<CollectionSource> Collections,
    IReadOnlyList<FolderSource> Folders,
    IReadOnlyList<string> Formats)
{
    /// <summary>
    /// Gets the data of no library: nothing to suggest.
    /// </summary>
    public static SuggestionData Empty { get; } = new([], [], [], []);
}

/// <summary>
/// A tag that can be suggested.
/// </summary>
public sealed record TagSource
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TagSource"/> class.
    /// </summary>
    /// <param name="name">The tag as shown and as put into the filter.</param>
    /// <param name="itemCount">The number of items with it (Excluded items left out).</param>
    public TagSource(string name, int itemCount)
    {
        Name = name;
        ItemCount = itemCount;
        Key = SuggestionMatcher.Fold(name);
    }

    /// <summary>
    /// Gets the tag as shown and as put into the filter.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the number of items with the tag.
    /// </summary>
    public int ItemCount { get; }

    /// <summary>
    /// Gets the tag folded for matching (<see cref="SuggestionMatcher.Fold"/>).
    /// </summary>
    public string Key { get; }
}

/// <summary>
/// A collection that can be suggested.
/// </summary>
public sealed record CollectionSource
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CollectionSource"/> class.
    /// </summary>
    /// <param name="value">The collection filter's option value (the collection ID).</param>
    /// <param name="name">The collection's name.</param>
    /// <param name="path">The names of its parents and its own, outermost first.</param>
    /// <param name="itemCount">The number of items it holds, or <see langword="null"/> if not known.</param>
    public CollectionSource(string value, string name, IReadOnlyList<string> path, int? itemCount)
    {
        Value = value;
        Name = name;
        Path = path;
        ItemCount = itemCount;
        Words = SuggestionMatcher.WordKeys(name);
    }

    /// <summary>
    /// Gets the collection filter's option value.
    /// </summary>
    public string Value { get; }

    /// <summary>
    /// Gets the collection's name.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the names of its parents and its own, outermost first; one name for a top-level collection.
    /// </summary>
    public IReadOnlyList<string> Path { get; }

    /// <summary>
    /// Gets the number of items it holds, or <see langword="null"/> if not known.
    /// </summary>
    public int? ItemCount { get; }

    /// <summary>
    /// Gets the folded name and the folded rest of it from each word on, for matching the start of any word.
    /// </summary>
    internal IReadOnlyList<string> Words { get; }
}

/// <summary>
/// An indexed folder that can be suggested as a <c>folder:</c> value.
/// </summary>
/// <param name="Value">The folder filter's option value.</param>
/// <param name="Name">The folder's name (the last part of its path), which <c>folder:</c> takes.</param>
/// <param name="Path">The folder's full path, as shown.</param>
public sealed record FolderSource(string Value, string Name, string Path);
