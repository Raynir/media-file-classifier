using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.Ui.ViewModels.Libraries;
using MediaFileClassifier.UseCases.Analysis.AnalyzeScope;
using MediaFileClassifier.UseCases.Analysis.Keyframes;
using MediatR;

namespace MediaFileClassifier.Ui.Analysis;

/// <summary>
/// Asks, before an analysis the user starts, about the videos that need more than 256 frames, which only happens
/// without a limit on frames (MFC-1246, D1386). Automatic analysis after an import and retries don't ask.
/// </summary>
/// <param name="sender">Sends the scope query and the estimate.</param>
/// <param name="dialogs">Shows the question.</param>
/// <param name="localizer">UI strings.</param>
public sealed class LongVideoQuestion(ISender sender, IAnalysisDialogs dialogs, Localizer localizer)
{
    /// <summary>
    /// The most videos the question names.
    /// </summary>
    public const int NamedVideos = 5;

    /// <summary>
    /// Asks when the items include long videos that will be read.
    /// </summary>
    /// <param name="items">The items, from <see cref="ResolveAnalysisScopeQuery"/>.</param>
    /// <param name="analyzers">The analyzers to run, or <see langword="null"/> for the whole profile.</param>
    /// <param name="stageable">Whether the results may be staged.</param>
    /// <returns>The answer, or <see langword="null"/> when nothing needed asking.</returns>
    public async Task<LongVideoAnswer?> AskAsync(
        AnalysisScopeItems items, IReadOnlyCollection<string>? analyzers = null, bool stageable = false)
    {
        ArgumentNullException.ThrowIfNull(items);

        var videos = items.LongVideos.Where(video => ReadsFrames(video.ItemId, items, analyzers)).ToList();
        if (videos.Count == 0)
        {
            return null;
        }

        var frames = videos.Sum(video => (long)video.Frames);
        var reduced = items.VideoFrames - frames + ((long)videos.Count * VideoFrameLimit.ReducedFrames);
        var lines = videos.Take(NamedVideos)
            .Select(video => $"{video.FileName} · {Format.Duration(video.Duration)}")
            .ToList();
        if (videos.Count > NamedVideos)
        {
            lines.Add(localizer.Format("Analyze_LongVideosMore", Format.Number(videos.Count - NamedVideos)));
        }

        var one = videos.Count == 1;
        return await dialogs.ConfirmLongVideosAsync(new LongVideoPrompt(
            await MessageAsync(items.Count, items.Images, items.VideoFrames),
            await MessageAsync(items.Count, items.Images, reduced),
            localizer.Format(one ? "Analyze_LongVideo" : "Analyze_LongVideos", Format.Number(videos.Count), Format.Number(Rounded(frames))),
            lines,
            localizer.Format(one ? "Analyze_ReduceLongVideo" : "Analyze_ReduceLongVideos", VideoFrameLimit.ReducedFrames),
            stageable));
    }

    /// <summary>
    /// Asks about given items when they include long videos.
    /// </summary>
    /// <param name="itemIds">The items.</param>
    /// <param name="analyzers">The analyzers to run, or <see langword="null"/> for the whole profile.</param>
    /// <returns>The answer, or <see langword="null"/> when nothing needed asking.</returns>
    public async Task<LongVideoAnswer?> AskForItemsAsync(IReadOnlyCollection<Id<MediaItem>> itemIds, IReadOnlyCollection<string>? analyzers = null) =>
        await AskAsync(await sender.Send(new ResolveAnalysisScopeQuery(AnalysisScope.Items(itemIds), analyzers)), analyzers);

    /// <summary>
    /// Gets the words of the question every large run asks, e.g. "Analyze 340 items? This takes about 48 min …".
    /// </summary>
    /// <param name="count">The number of items.</param>
    /// <param name="images">How many of them are not videos.</param>
    /// <param name="videoFrames">The frames of the videos.</param>
    /// <returns>The words.</returns>
    public async Task<string> MessageAsync(int count, int images, long videoFrames)
    {
        var items = IndexedFolderViewModel.ItemCountText(localizer, count);
        var estimate = await sender.Send(new GetAnalysisEstimateQuery(images, videoFrames));
        return estimate is { } time
            ? localizer.Format("Analyze_ConfirmEstimate", items, new ProgressText(localizer).TimeLeft(time))
            : localizer.Format("Analyze_Confirm", items);
    }

    // Transcripts read the sound only.
    private static bool ReadsFrames(Id<MediaItem> itemId, AnalysisScopeItems items, IReadOnlyCollection<string>? analyzers)
    {
        var run = items.ItemAnalyzers is { } each && each.TryGetValue(itemId, out var own) ? own : analyzers;
        return run is null || run.Any(analyzer => analyzer != AnalyzerKeys.Transcript);
    }

    private static long Rounded(long frames)
    {
        var step = frames < 1000 ? 10 : 100;
        return (frames + (step / 2)) / step * step;
    }
}
