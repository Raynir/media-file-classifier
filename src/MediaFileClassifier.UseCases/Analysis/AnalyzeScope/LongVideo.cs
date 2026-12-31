using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.UseCases.Analysis.Keyframes;

namespace MediaFileClassifier.UseCases.Analysis.AnalyzeScope;

/// <summary>
/// A video of a scope that needs more than <see cref="VideoFrameLimit.LongVideoFrames"/> frames, which only happens
/// without a frame limit (D1386).
/// </summary>
/// <param name="ItemId">The video.</param>
/// <param name="FileName">Its file name.</param>
/// <param name="Duration">Its duration.</param>
/// <param name="Frames">About how many frames it needs.</param>
public sealed record LongVideo(Id<MediaItem> ItemId, string FileName, TimeSpan Duration, int Frames);
