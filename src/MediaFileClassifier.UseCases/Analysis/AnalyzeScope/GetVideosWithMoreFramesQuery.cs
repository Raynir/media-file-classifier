using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.UseCases.Analysis.Keyframes;
using MediatR;

namespace MediaFileClassifier.UseCases.Analysis.AnalyzeScope;

/// <summary>
/// Finds the analyzed videos that may get more frames under the present limit than under the one they were analyzed
/// with (MFC-1246, D1387): those that kept as many frames as that limit, or are longer than that many times 5 seconds.
/// It is a guess, since a video doesn't record how many scenes it has.
/// </summary>
public sealed record GetVideosWithMoreFramesQuery : IRequest<IReadOnlyList<Id<MediaItem>>>;

/// <summary>
/// Handles <see cref="GetVideosWithMoreFramesQuery"/>.
/// </summary>
/// <param name="session">The open library.</param>
/// <param name="settings">The settings.</param>
/// <param name="history">The limits that applied before.</param>
public sealed class GetVideosWithMoreFramesQueryHandler(ILibrarySession session, ISettingsStore settings, VideoFrameLimitHistory history)
    : IRequestHandler<GetVideosWithMoreFramesQuery, IReadOnlyList<Id<MediaItem>>>
{
    private static readonly TimeSpan SecondsPerFrame = TimeSpan.FromSeconds(5);

    /// <inheritdoc />
    public async Task<IReadOnlyList<Id<MediaItem>>> Handle(GetVideosWithMoreFramesQuery request, CancellationToken cancellationToken)
    {
        if (session.Current is not { } library || history.IsEmpty)
        {
            return [];
        }

        var limit = VideoFrameLimit.Resolve(settings);
        var analyzed = (await library.Keyframes.GetAnalyzedAsync(cancellationToken).ConfigureAwait(false))
            .Select(video => (Video: video, Before: history.LimitAt(video.AnalyzedAt)))
            .Where(video => video.Before < limit)
            .ToDictionary(video => video.Video.ItemId);

        var found = new List<Id<MediaItem>>();
        foreach (var chunk in analyzed.Keys.Chunk(ResolveAnalysisScopeQueryHandler.DefaultPageSize))
        {
            foreach (var summary in await library.Items.GetSummariesByIdsAsync(chunk, cancellationToken).ConfigureAwait(false))
            {
                var (video, before) = analyzed[summary.Id];
                if (summary.MediaType == MediaType.Video && summary.Status != MediaItemStatus.Missing
                    && (video.Frames >= before || summary.Duration > SecondsPerFrame * before))
                {
                    found.Add(summary.Id);
                }
            }
        }

        return found;
    }
}
