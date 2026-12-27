using MediaFileClassifier.Domain.Metadata;

namespace MediaFileClassifier.Infrastructure.Abstractions.Repositories;

/// <summary>
/// Reads the tags of a whole library (E07-S05-T01). It counts what items show: effective tags of items that are neither
/// excluded nor hidden behind another file, as the tag filter finds them.
/// </summary>
public interface ITagRepository
{
    /// <summary>
    /// Gets every tag that an item shows, one per name ignoring case.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The tags, most used first, then by name.</returns>
    Task<IReadOnlyList<TagUsage>> GetOverviewAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts the items that show at least one of some tags, e.g. those a merge of them will change.
    /// </summary>
    /// <param name="tags">The tags.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The counts.</returns>
    Task<TagCounts> CountItemsAsync(IReadOnlyCollection<TagName> tags, CancellationToken cancellationToken = default);
}

/// <summary>
/// A tag with the items that show it.
/// </summary>
/// <param name="Tag">The tag. If items spell it differently, it's one of the spellings, always the same one.</param>
/// <param name="OtherForm">Its other-language form, rather a written one than one from the dictionary; <see langword="null"/> if it has none.</param>
/// <param name="Counts">The items.</param>
public sealed record TagUsage(TagName Tag, string? OtherForm, TagCounts Counts);

/// <summary>
/// Numbers of items by where their tag comes from. An item can have a tag from several sources, so they can add up to more
/// than <see cref="Items"/>.
/// </summary>
/// <param name="Items">Items that show the tag.</param>
/// <param name="FromAi">Those that have it from the AI.</param>
/// <param name="FromUser">Those that have it from the user.</param>
/// <param name="FromFile">Those that have it from the file.</param>
public sealed record TagCounts(int Items, int FromAi, int FromUser, int FromFile)
{
    /// <summary>
    /// Gets the counts of a tag nothing shows.
    /// </summary>
    public static TagCounts None { get; } = new(0, 0, 0, 0);
}
