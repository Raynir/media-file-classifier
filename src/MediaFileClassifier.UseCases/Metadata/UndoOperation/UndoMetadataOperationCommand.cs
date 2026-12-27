using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.CustomFields.UndoCustomFieldOperation;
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
/// <param name="sender">Sends the undo of custom field operations.</param>
public sealed class UndoMetadataOperationCommandHandler(ILibrarySession session, IPublisher publisher, LibraryWorkRegistry? work = null, ISender? sender = null)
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

        // These restore the field or choice too, all or nothing. A refused one changes nothing; the UI that offers the undo
        // sends the custom field command itself to say why.
        if (sender is not null
            && await library.MetadataHistory.GetOperationAsync(request.OperationId, cancellationToken).ConfigureAwait(false)
                is { Kind: MetadataOperationKind.CustomFieldChange or MetadataOperationKind.CustomFieldDelete or MetadataOperationKind.CustomFieldChoiceDelete })
        {
            var progress = request.Progress is { } report ? new CountProgress(report) : null;
            var result = await sender.Send(new UndoCustomFieldOperationCommand(request.OperationId, progress), cancellationToken).ConfigureAwait(false);
            return new MetadataUndoCounts(result.ChangedItems, result.SkippedItems, result.SkippedItems);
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
                    new ItemsMetadataChanged(written, ItemMetadataChange.Fields | ItemMetadataChange.Tags | ItemMetadataChange.CustomFields) { Fields = Enum.GetValues<DescriptiveField>().ToHashSet() },
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private sealed class CountProgress(IProgress<int> progress) : IProgress<CustomFieldProgress>
    {
        public void Report(CustomFieldProgress value) => progress.Report(value.Done);
    }
}
