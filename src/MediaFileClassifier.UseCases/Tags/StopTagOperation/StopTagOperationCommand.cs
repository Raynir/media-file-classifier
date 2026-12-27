using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Tags.Operations;
using MediatR;

namespace MediaFileClassifier.UseCases.Tags.StopTagOperation;

/// <summary>
/// Stops a running or waiting tag operation, or its undo (D1181). What is done stays, and its rules are removed.
/// </summary>
/// <param name="OperationId">The operation.</param>
public sealed record StopTagOperationCommand(Id<MetadataOperation> OperationId) : IRequest<bool>;

/// <summary>
/// Handles <see cref="StopTagOperationCommand"/>: returns whether there was something to stop.
/// </summary>
/// <param name="session">The open library.</param>
/// <param name="queue">The queue.</param>
public sealed class StopTagOperationCommandHandler(ILibrarySession session, TagOperationQueue queue) : IRequestHandler<StopTagOperationCommand, bool>
{
    /// <inheritdoc />
    public async Task<bool> Handle(StopTagOperationCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return session.Current is { } library && await queue.StopAsync(library, request.OperationId, cancellationToken).ConfigureAwait(false);
    }
}
