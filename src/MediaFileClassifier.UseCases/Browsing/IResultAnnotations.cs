using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Search;

namespace MediaFileClassifier.UseCases.Browsing;

/// <summary>
/// What kind of match a <see cref="MatchMoment"/> comes from (E09-S06).
/// </summary>
public enum MomentKind
{
    /// <summary>
    /// The keyframe whose embedding is closest to the query (E09-S06-T03).
    /// </summary>
    Keyframe,

    /// <summary>
    /// The transcript segment that matched the query's words (E09-S06-T04).
    /// </summary>
    Transcript,
}

/// <summary>
/// The moment of a video or animated image where a result matched (E09-S06): where the preview opens.
/// </summary>
/// <param name="Time">The position in the media: a keyframe's timestamp, or a transcript segment's start.</param>
/// <param name="Kind">What the moment comes from.</param>
/// <param name="SegmentIndex">For <see cref="MomentKind.Transcript"/>, the matching segment's position in the item's
/// transcript, from 0; <c>null</c> otherwise.</param>
public sealed record MatchMoment(TimeSpan Time, MomentKind Kind, int? SegmentIndex = null);

/// <summary>
/// Why a result is in the list (E09-S01-T04), and where it matched (E09-S06).
/// </summary>
/// <param name="Fields">The fields the keyword search matched; <see cref="SearchFields.None"/> for a result only the
/// semantic search found.</param>
/// <param name="IsSemantic">Whether the semantic search found it too.</param>
/// <param name="IsLessRelevant">Whether it falls below the relevance threshold and is only shown on request.</param>
/// <param name="IsSource">Whether it's the item a "find similar" search started from, shown first and marked Source
/// (D053).</param>
public sealed record ResultMatch(SearchFields Fields, bool IsSemantic, bool IsLessRelevant, bool IsSource = false)
{
    /// <summary>
    /// Gets the best keyframe of a semantic hit with keyframes (E09-S06-T03), or <c>null</c>.
    /// </summary>
    public MatchMoment? KeyframeMoment { get; init; }

    /// <summary>
    /// Gets the best matching transcript segment (E09-S06-T04), or <c>null</c>.
    /// </summary>
    public MatchMoment? TranscriptMoment { get; init; }

    /// <summary>
    /// Gets the terms the keyword search matched, for highlighting (E09-S06-T02); empty when it matched none.
    /// </summary>
    public IReadOnlyList<string> MatchedTerms { get; init; } = [];

    /// <summary>
    /// Gets the moment the preview opens at: a transcript match with words wins over the best keyframe (D886), or
    /// <c>null</c> when neither is known.
    /// </summary>
    public MatchMoment? BestMoment => TranscriptMoment ?? KeyframeMoment;
}

/// <summary>
/// Implemented by a result source that can say why it returned a result. The browser asks it for the tiles on screen.
/// </summary>
public interface IResultAnnotations
{
    /// <summary>
    /// Gets why an item is in the results, for the pages loaded so far.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <returns>The reason, or <see langword="null"/> for browsing or an item that isn't loaded.</returns>
    ResultMatch? GetMatch(Id<MediaItem> itemId);
}
