using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.Tags.Operations;
using MediatR;

namespace MediaFileClassifier.UseCases.Tags.GetTagOperations;

/// <summary>
/// Gets the tag operations of the open library, newest first, for the Changes tab.
/// </summary>
/// <param name="Offset">How many to skip.</param>
/// <param name="Limit">The most to return.</param>
public sealed record GetTagOperationsQuery(int Offset = 0, int Limit = 100) : IRequest<IReadOnlyList<TagOperation>>;

/// <summary>
/// Counts what undoing a tag operation would do now, without changing anything.
/// </summary>
/// <param name="OperationId">The operation.</param>
public sealed record PreviewTagUndoQuery(Id<MetadataOperation> OperationId) : IRequest<MetadataUndoCounts>;

/// <summary>
/// Handles <see cref="GetTagOperationsQuery"/> and <see cref="PreviewTagUndoQuery"/>.
/// </summary>
/// <param name="session">The open library.</param>
/// <param name="queue">The queue, which is started if something waits.</param>
/// <param name="jobs">The job system.</param>
public sealed class GetTagOperationsQueryHandler(ILibrarySession session, TagOperationQueue queue, IJobSystem? jobs = null)
    : IRequestHandler<GetTagOperationsQuery, IReadOnlyList<TagOperation>>, IRequestHandler<PreviewTagUndoQuery, MetadataUndoCounts>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<TagOperation>> Handle(GetTagOperationsQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library)
        {
            return [];
        }

        // Only a crash between two operations leaves one waiting without a job. Seeing the list gets it going.
        if (jobs?.Current is { } scheduler && ReferenceEquals(scheduler.Library, library))
        {
            await queue.DispatchAsync(scheduler, cancellationToken).ConfigureAwait(false);
        }

        return await library.TagOperations.GetAsync(request.Offset, request.Limit, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<MetadataUndoCounts> Handle(PreviewTagUndoQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return session.Current is { } library
            ? await library.MetadataHistory.PreviewUndoAsync(request.OperationId, cancellationToken).ConfigureAwait(false)
            : MetadataUndoCounts.None;
    }
}
