using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;

namespace MediaFileClassifier.Domain.Searches;

/// <summary>
/// A search the user saved to run again from the navigation panel, like a smart folder (E09-S09, D781).
/// </summary>
/// <remarks>
/// Invariants: the name is trimmed, not blank and at most <see cref="MaxNameLength"/> characters (the collections rule,
/// D783); names are unique ignoring case, which the repository checks. The search itself is a
/// <see cref="SavedSearchQuery"/>; filters are stored as JSON, so the filter model can grow without changing this entity.
/// </remarks>
public sealed class SavedSearch
{
    /// <summary>
    /// The longest name allowed, in characters.
    /// </summary>
    public const int MaxNameLength = 100;

    /// <summary>
    /// Initializes a new instance of the <see cref="SavedSearch"/> class.
    /// </summary>
    /// <param name="id">Its ID.</param>
    /// <param name="name">Its name.</param>
    /// <param name="query">The search.</param>
    /// <param name="createdAt">When it was saved.</param>
    /// <param name="updatedAt">When it was last renamed or updated; the creation time if never.</param>
    /// <exception cref="ArgumentException">The name is blank or too long.</exception>
    public SavedSearch(Id<SavedSearch> id, string name, SavedSearchQuery query, DateTimeOffset createdAt, DateTimeOffset? updatedAt = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        Id = id;
        Name = ValidName(name);
        CreatedAt = createdAt;
        UpdatedAt = updatedAt ?? createdAt;
        Set(query);
    }

    // For EF Core, which sets the stored values.
    private SavedSearch()
    {
        Name = string.Empty;
    }

    public Id<SavedSearch> Id { get; private set; }

    public string Name { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// Gets when it was last renamed or updated with the current search.
    /// </summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>
    /// Gets the search it runs.
    /// </summary>
    public SavedSearchQuery Query => SavedSearchQuery.FromStored(
        Kind,
        QueryText,
        FiltersJson,
        Sort,
        SortDescending,
        SimilarItemIds,
        SimilarName,
        ImageName,
        ImageEmbedding,
        ImageModelId,
        ImageCopy).WithSortField(SortFieldId);

    // The stored columns of Query; the domain reads them through Query.
    private SavedSearchKind Kind { get; set; }

    /// <summary>
    /// Gets the plain-text query (D022), operators included.
    /// </summary>
    private string QueryText { get; set; } = string.Empty;

    private string? FiltersJson { get; set; }

    private SortMode Sort { get; set; } = SortMode.Relevance;

    private bool SortDescending { get; set; } = true;

    private Id<CustomField>? SortFieldId { get; set; }

    private IReadOnlyList<Id<MediaItem>> SimilarItemIds { get; set; } = [];

    private string? SimilarName { get; set; }

    private string? ImageName { get; set; }

    private float[]? ImageEmbedding { get; set; }

    private Id<ModelRegistration>? ImageModelId { get; set; }

    private byte[]? ImageCopy { get; set; }

    /// <summary>
    /// Creates a saved search with a new ID.
    /// </summary>
    /// <param name="name">Its name.</param>
    /// <param name="query">The search.</param>
    /// <param name="now">The time it's saved.</param>
    /// <returns>The saved search.</returns>
    public static SavedSearch Create(string name, SavedSearchQuery query, DateTimeOffset now) => new(Id<SavedSearch>.New(), name, query, now);

    /// <summary>
    /// Checks a name a user typed. Uniqueness isn't checked here.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>Whether the name can be used once trimmed.</returns>
    public static bool IsValidName(string? name) => !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= MaxNameLength;

    /// <summary>
    /// Tells whether two names count as the same: equal once trimmed, ignoring case.
    /// </summary>
    /// <param name="left">A name.</param>
    /// <param name="right">Another name.</param>
    /// <returns>Whether they're the same name.</returns>
    public static bool IsSameName(string left, string right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        return string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Renames it.
    /// </summary>
    /// <param name="name">The new name.</param>
    /// <param name="now">The time.</param>
    /// <exception cref="ArgumentException">The name is blank or too long.</exception>
    public void Rename(string name, DateTimeOffset now)
    {
        Name = ValidName(name);
        UpdatedAt = now;
    }

    /// <summary>
    /// Replaces the search it runs, e.g. with the current one (D784).
    /// </summary>
    /// <param name="query">The search.</param>
    /// <param name="now">The time.</param>
    public void Update(SavedSearchQuery query, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(query);
        Set(query);
        UpdatedAt = now;
    }

    private static string ValidName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var trimmed = name.Trim();
        return trimmed.Length > MaxNameLength
            ? throw new ArgumentException($"The name is longer than {MaxNameLength} characters.", nameof(name))
            : trimmed;
    }

    private void Set(SavedSearchQuery query)
    {
        Kind = query.Kind;
        QueryText = query.Text;
        FiltersJson = query.FiltersJson;
        Sort = query.Sort;
        SortDescending = query.SortDescending;
        SortFieldId = query.SortFieldId;
        SimilarItemIds = query.SimilarItemIds;
        SimilarName = query.SimilarName;
        ImageName = query.ImageName;
        ImageEmbedding = query.ImageEmbedding?.ToArray();
        ImageModelId = query.ImageModelId;
        ImageCopy = query.ImageCopy?.ToArray();
    }
}
