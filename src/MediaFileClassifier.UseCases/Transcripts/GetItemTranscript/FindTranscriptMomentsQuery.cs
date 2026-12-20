using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediatR;

namespace MediaFileClassifier.UseCases.Transcripts.GetItemTranscript;

/// <summary>
/// Finds, for each item of a page of search hits, the transcript segment that best matches the search words
/// (E09-S06-T04), so a transcript match can open the video at the spoken words.
/// </summary>
/// <param name="ItemIds">The hits whose transcript matched.</param>
/// <param name="Terms">The search words.</param>
public sealed record FindTranscriptMomentsQuery(IReadOnlyCollection<Id<MediaItem>> ItemIds, IReadOnlyList<string> Terms)
    : IRequest<IReadOnlyDictionary<Id<MediaItem>, TranscriptSegmentMatch>>;

/// <summary>
/// Handles <see cref="FindTranscriptMomentsQuery"/>.
/// </summary>
/// <param name="session">The library session.</param>
public sealed class FindTranscriptMomentsQueryHandler(ILibrarySession session)
    : IRequestHandler<FindTranscriptMomentsQuery, IReadOnlyDictionary<Id<MediaItem>, TranscriptSegmentMatch>>
{
    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<Id<MediaItem>, TranscriptSegmentMatch>> Handle(
        FindTranscriptMomentsQuery request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (session.Current is not { } open || request.ItemIds.Count == 0 || request.Terms.Count == 0)
        {
            return new Dictionary<Id<MediaItem>, TranscriptSegmentMatch>();
        }

        return await open.Transcripts.FindMatchingSegmentsAsync(request.ItemIds, request.Terms, cancellationToken).ConfigureAwait(false);
    }
}
