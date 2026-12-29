using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.UseCases.Tags.Operations;
using MediatR;

namespace MediaFileClassifier.UseCases.Tags.ResumeTagOperation;

/// <summary>
/// Goes on with a stopped or failed tag operation: Continue and Try again (D1181). Its rules come back.
/// </summary>
/// <param name="OperationId">The operation.</param>
public sealed record ContinueTagOperationCommand(Id<MetadataOperation> OperationId) : IRequest<TagOperationResult>;

/// <summary>
/// Undoes a tag operation as a job: its rules go first, then each item gets its old tags back, unless a tag the operation
/// gave or took there was changed since (D1211). A stopped undo goes on.
/// </summary>
/// <param name="OperationId">The operation.</param>
public sealed record UndoTagOperationCommand(Id<MetadataOperation> OperationId) : IRequest<TagOperationResult>;

/// <summary>
/// Handles <see cref="ContinueTagOperationCommand"/> and <see cref="UndoTagOperationCommand"/>.
/// </summary>
/// <param name="requests">Stores and queues the request.</param>
/// <param name="clock">The clock.</param>
public sealed class ResumeTagOperationCommandHandler(TagOperationRequests requests, TimeProvider clock)
    : IRequestHandler<ContinueTagOperationCommand, TagOperationResult>, IRequestHandler<UndoTagOperationCommand, TagOperationResult>
{
    /// <inheritdoc />
    public Task<TagOperationResult> Handle(ContinueTagOperationCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return AskAsync(request.OperationId, TagOperationAction.Run, cancellationToken);
    }

    /// <inheritdoc />
    public Task<TagOperationResult> Handle(UndoTagOperationCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return AskAsync(request.OperationId, TagOperationAction.Undo, cancellationToken);
    }

    private Task<TagOperationResult> AskAsync(Id<MetadataOperation> id, TagOperationAction action, CancellationToken cancellationToken) =>
        requests.AskAsync(
            async library => (await library.TagOperations.UpdateAsync(
                id, (stored, rules) => stored.Ask(action, clock.GetUtcNow()) is { } asked ? (asked, rules) : null, cancellationToken).ConfigureAwait(false))?.OperationId,
            cancellationToken);
}
