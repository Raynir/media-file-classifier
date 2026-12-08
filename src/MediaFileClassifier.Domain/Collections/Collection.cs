using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Domain.Collections;

/// <summary>
/// A user-made group of items (E11). A collection can sit inside another one, at any depth, and still hold items of its
/// own (E11-S04); <see cref="ParentId"/> existed from the start, so nesting needed no data migration (D023).
/// </summary>
/// <remarks>Invariants: the name is not blank, and a collection isn't its own parent. Names are unique among siblings,
/// ignoring case, and a collection is never moved into one of its descendants; the repository checks both, since they
/// need the other collections.</remarks>
public sealed class Collection
{
    /// <summary>
    /// The longest name allowed, in characters.
    /// </summary>
    public const int MaxNameLength = 100;

    /// <summary>
    /// Initializes a new instance of the <see cref="Collection"/> class from stored values.
    /// </summary>
    /// <param name="id">Collection ID.</param>
    /// <param name="name">Display name.</param>
    /// <param name="parentId">Parent collection, or <see langword="null"/> for a top-level one.</param>
    /// <param name="createdAt">Creation date.</param>
    /// <param name="coverItemId">The item chosen as the cover (E11-S03), or <see langword="null"/> for the first item.</param>
    /// <param name="includeSubCollections">Whether opening it shows its sub-collections' items too (E11-S04).</param>
    /// <param name="coverFile">The name of the custom cover image in the library's covers folder (E11-S03), or <see langword="null"/>.</param>
    public Collection(
        Id<Collection> id,
        string name,
        Id<Collection>? parentId,
        DateTimeOffset createdAt,
        Id<MediaItem>? coverItemId = null,
        bool includeSubCollections = true,
        string? coverFile = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (parentId == id)
        {
            throw new ArgumentException("A collection can't be its own parent.", nameof(parentId));
        }

        Id = id;
        Name = name.Trim();
        ParentId = parentId;
        CreatedAt = createdAt;
        CoverItemId = coverItemId;
        IncludeSubCollections = includeSubCollections;
        CoverFile = string.IsNullOrWhiteSpace(coverFile) ? null : coverFile;
        if (CoverFile is not null)
        {
            CoverItemId = null;
        }
    }

    public Id<Collection> Id { get; }

    public string Name { get; private set; }

    /// <summary>
    /// Gets the parent collection, or <see langword="null"/> for a top-level collection.
    /// </summary>
    public Id<Collection>? ParentId { get; private set; }

    public DateTimeOffset CreatedAt { get; }

    /// <summary>
    /// Gets the item chosen as the cover (E11-S03), or <see langword="null"/> to use the first item. Forgetting the item
    /// clears it.
    /// </summary>
    public Id<MediaItem>? CoverItemId { get; private set; }

    /// <summary>
    /// Gets the name of the custom cover image, a small copy kept in the library's covers folder (E11-S03, D705), or
    /// <see langword="null"/> when the cover is an item or the default. Never set together with <see cref="CoverItemId"/>.
    /// </summary>
    public string? CoverFile { get; private set; }

    /// <summary>
    /// Gets a value indicating whether opening the collection, or filtering by it, shows its sub-collections' items too
    /// (E11-S04). On by default; it only matters once the collection has sub-collections.
    /// </summary>
    public bool IncludeSubCollections { get; private set; }

    public static Collection Create(string name, DateTimeOffset now) => new(Id<Collection>.New(), name, null, now);

    /// <summary>
    /// Creates a collection inside another one, or a top-level one.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <param name="parentId">The parent, or <see langword="null"/> for the top level.</param>
    /// <param name="now">The creation time.</param>
    /// <returns>The new collection.</returns>
    public static Collection Create(string name, Id<Collection>? parentId, DateTimeOffset now) => new(Id<Collection>.New(), name, parentId, now);

    public void Rename(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        Name = name.Trim();
    }

    /// <summary>
    /// Gives the collection a new parent. Whether that makes a cycle or a name clash is checked by the repository.
    /// </summary>
    /// <param name="parentId">The new parent, or <see langword="null"/> for the top level.</param>
    /// <exception cref="ArgumentException">The parent is the collection itself.</exception>
    public void MoveTo(Id<Collection>? parentId)
    {
        if (parentId == Id)
        {
            throw new ArgumentException("A collection can't be its own parent.", nameof(parentId));
        }

        ParentId = parentId;
    }

    /// <summary>
    /// Pins an item as the cover; a custom image no longer applies.
    /// </summary>
    /// <param name="itemId">The item.</param>
    public void SetCoverItem(Id<MediaItem> itemId)
    {
        CoverItemId = itemId;
        CoverFile = null;
    }

    /// <summary>
    /// Uses a custom image as the cover; a pinned item no longer applies.
    /// </summary>
    /// <param name="fileName">The image's file name in the covers folder.</param>
    public void SetCoverFile(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        CoverFile = fileName;
        CoverItemId = null;
    }

    /// <summary>
    /// Goes back to the default cover, the first item.
    /// </summary>
    public void ResetCover()
    {
        CoverItemId = null;
        CoverFile = null;
    }

    /// <summary>
    /// Sets whether opening the collection shows its sub-collections' items too.
    /// </summary>
    /// <param name="include">Whether to include them.</param>
    public void SetIncludeSubCollections(bool include) => IncludeSubCollections = include;

    /// <summary>
    /// Checks a name a user typed for a new or renamed collection. Uniqueness among siblings isn't checked here.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>The problem, or <see langword="null"/> if the name can be used once trimmed.</returns>
    public static CollectionNameError? CheckName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? CollectionNameError.Blank
        : name.Trim().Length > MaxNameLength ? CollectionNameError.TooLong
        : null;

    /// <summary>
    /// Tells whether two collection names count as the same: equal once trimmed, ignoring case.
    /// </summary>
    /// <param name="left">A name.</param>
    /// <param name="right">Another name.</param>
    /// <returns>Whether they're the same name.</returns>
    public static bool IsSameName(string left, string right) =>
        string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Finds a free name for a collection that moves to a level where its name is taken: "Italy 2024 (2)", "Italy 2024 (3)"
    /// and so on (E11-S04). The name is shortened if needed, so the result stays within <see cref="MaxNameLength"/>.
    /// </summary>
    /// <param name="name">The collection's name.</param>
    /// <param name="isTaken">Tells whether a name is taken at the new level.</param>
    /// <returns>The name itself if it's free, otherwise the first free numbered name.</returns>
    public static string FindFreeName(string name, Func<string, bool> isTaken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(isTaken);

        var trimmed = name.Trim();
        if (!isTaken(trimmed))
        {
            return trimmed;
        }

        for (var number = 2; ; number++)
        {
            var suffix = $" ({number})";
            var stem = trimmed;
            if (stem.Length + suffix.Length > MaxNameLength)
            {
                var length = MaxNameLength - suffix.Length;
                stem = stem[..(char.IsHighSurrogate(stem[length - 1]) ? length - 1 : length)].TrimEnd();
            }

            var candidate = stem + suffix;
            if (!isTaken(candidate))
            {
                return candidate;
            }
        }
    }
}
