namespace MediaFileClassifier.Infrastructure.Abstractions.Matching;

/// <summary>
/// Options of an <see cref="IFileMatcher"/>.
/// </summary>
/// <param name="SkipExcluded">Whether items the user removed from the library (status
/// <see cref="Domain.Media.MediaItemStatus.Excluded"/>) are left out of every tier, so a lower tier can still match a
/// live item. A metadata import sets it (user's choice, 2026-12-21); move detection pairs with removed items (D443),
/// so it doesn't.</param>
public sealed record FileMatcherOptions(bool SkipExcluded = false)
{
    /// <summary>
    /// Gets the default options: every item is a candidate.
    /// </summary>
    public static FileMatcherOptions Default { get; } = new();
}
