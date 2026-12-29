using MediaFileClassifier.Domain.Metadata;

namespace MediaFileClassifier.Domain.Tags;

/// <summary>
/// A tag rule of a library (E07-S05-T03, D1177, D1178): new AI tags and keywords read from files that carry the source
/// name get the target's name, or are dropped when the rule blocks them. Tags the user types aren't affected.
/// </summary>
/// <param name="Source">The name the rule is for, ignoring case.</param>
/// <param name="Target">The name it becomes; <see langword="null"/> when the name is blocked.</param>
/// <param name="CreatedAt">When the rule was made.</param>
public sealed record TagRule(TagName Source, TagName? Target, DateTimeOffset CreatedAt)
{
    /// <summary>
    /// Gets the target's other-language form if someone wrote it. Without one it's derived as for a typed tag (D047).
    /// </summary>
    public string? OtherForm { get; init; }

    /// <summary>
    /// Gets a value indicating whether the rule drops the tag.
    /// </summary>
    public bool IsBlock => Target is null;
}
