using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Domain.Collections;

/// <summary>
/// A user-made group of items (E11). Collections start flat; <see cref="ParentId"/> is reserved for nesting,
/// so adding it later needs no data migration (D023).
/// </summary>
/// <remarks>Invariants: the name is not blank, and a collection isn't its own parent. Names are unique among siblings,
/// ignoring case; the repository checks that, since it needs the siblings.</remarks>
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
    /// <param name="parentId">Parent collection. Unused until nesting is built.</param>
    /// <param name="createdAt">Creation date.</param>
    /// <param name="coverItemId">The item chosen as the cover (E11-S03), or <see langword="null"/> for the first item.</param>
    public Collection(Id<Collection> id, string name, Id<Collection>? parentId, DateTimeOffset createdAt, Id<MediaItem>? coverItemId = null)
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
    }

    public Id<Collection> Id { get; }

    public string Name { get; private set; }

    public Id<Collection>? ParentId { get; }

    public DateTimeOffset CreatedAt { get; }

    /// <summary>
    /// Gets the item chosen as the cover (E11-S03), or <see langword="null"/> to use the first item. Forgetting the item
    /// clears it.
    /// </summary>
    public Id<MediaItem>? CoverItemId { get; private set; }

    public static Collection Create(string name, DateTimeOffset now) => new(Id<Collection>.New(), name, null, now);

    public void Rename(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        Name = name.Trim();
    }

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
}
