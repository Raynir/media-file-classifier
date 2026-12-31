using MediaFileClassifier.Infrastructure.Abstractions.Frames;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;

namespace MediaFileClassifier.UseCases.Analysis.Keyframes;

/// <summary>
/// How many frames of a video are read (MFC-1240): the one place that turns <see cref="KeyframeSettings.MaxVideoFrames"/>
/// into a limit and a duration into a count, for the analysis, its time estimate and the question about long videos.
/// </summary>
public static class VideoFrameLimit
{
    /// <summary>
    /// The limit when there is none.
    /// </summary>
    public const int Unlimited = int.MaxValue;

    /// <summary>
    /// A video that needs more frames than this is a long one, which the user is asked about (D1386).
    /// </summary>
    public const int LongVideoFrames = KeyframeSettings.LargestMaxVideoFrames;

    /// <summary>
    /// The most frames of a long video when the user chose fewer for one analysis (D1386).
    /// </summary>
    public const int ReducedFrames = 16;

    /// <summary>
    /// Gets the most frames read of a video.
    /// </summary>
    /// <param name="settings">The settings, or <see langword="null"/> for the default limit.</param>
    /// <param name="itemLimit">The limit of this one analysis, which only ever lowers the setting's; <see langword="null"/> or below 1 for none.</param>
    /// <returns>The limit; <see cref="Unlimited"/> for none.</returns>
    public static int Resolve(ISettingsStore? settings, int? itemLimit = null)
    {
        var chosen = settings?.Get(KeyframeSettings.MaxVideoFrames) ?? KeyframeSettings.DefaultMaxVideoFrames;
        var limit = chosen == KeyframeSettings.NoVideoFrameLimit ? Unlimited : chosen;
        return itemLimit is > 0 ? Math.Clamp(itemLimit.Value, KeyframeSettings.SmallestMaxVideoFrames, limit) : limit;
    }

    /// <summary>
    /// Gets how many frames a video of a duration gets, as far as can be told without reading it: a video with more
    /// scenes than this gets one per scene, up to the limit.
    /// </summary>
    /// <param name="duration">The duration. A video with an unknown one is read at its start only, as the frame sampler does.</param>
    /// <param name="limit">The limit from <see cref="Resolve"/>.</param>
    /// <returns>The count.</returns>
    public static int Count(TimeSpan? duration, int limit) =>
        duration is { } length && length > TimeSpan.Zero ? (FrameSamplingOptions.Default with { MaxFrames = limit }).FrameCount(length) : 1;
}
