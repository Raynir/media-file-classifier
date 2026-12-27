using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediatR;

namespace MediaFileClassifier.UseCases.Metadata.UndoOperation;

/// <summary>
/// Undoes a library-wide operation from the edit history, also after a restart (MFC-1226, D1171). Values changed since
/// stay as they are and are counted (D1172). An ordinary bulk edit is undone by
/// <see cref="UndoBulkEdit.UndoBulkEditCommand"/>, without the history. When it's cancelled, what was put back stays,
/// and sending it again goes on from there.
/// </summary>
/// <param name="OperationId">The operation.</param>
/// <param name="Progress">Receives the number of items handled so far.</param>
public sealed record UndoMetadataOperationCommand(Id<MetadataOperation> OperationId, IProgress<int>? Progress = null) : IRequest<MetadataUndoCounts>;

/// <summary>
/// Handles <see cref="UndoMetadataOperationCommand"/>.
/// </summary>
/// <param name="session">The library session.</param>
/// <param name="publisher">Publishes the change notification.</param>
/// <param name="work">Tells a library switch about the undo: it asks first, and an undo it stops can go on later.</param>
public sealed class UndoMetadataOperationCommandHandler(ILibrarySession session, IPublisher publisher, LibraryWorkRegistry? work = null)
    : IRequestHandler<UndoMetadataOperationCommand, MetadataUndoCounts>
{
    /// <inheritdoc />
    public async Task<MetadataUndoCounts> Handle(UndoMetadataOperationCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library)
        {
            return MetadataUndoCounts.None;
        }

        using var running = work?.Begin(library, LibraryWorkKind.BulkAction, cancellationToken);
        var written = new List<Id<MediaItem>>();
        try
        {
            return await library.MetadataHistory.UndoAsync(request.OperationId, written.AddRange, request.Progress, running?.Token ?? cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            // Also after a cancelled undo: the batches before it are written.
            if (written.Count > 0)
            {
                await publisher.Publish(
                    new ItemsMetadataChanged(written, ItemMetadataChange.Fields | ItemMetadataChange.Tags) { Fields = Enum.GetValues<DescriptiveField>().ToHashSet() },
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
    }
}
