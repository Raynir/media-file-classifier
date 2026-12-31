using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Infrastructure.Abstractions.Repositories;

/// <summary>
/// The keyframes of an analyzed item.
/// </summary>
/// <param name="ItemId">The item.</param>
/// <param name="Frames">How many keyframes it kept.</param>
/// <param name="AnalyzedAt">When its search index or text recognition was last run.</param>
public sealed record AnalyzedKeyframes(Id<MediaItem> ItemId, int Frames, DateTimeOffset AnalyzedAt);
