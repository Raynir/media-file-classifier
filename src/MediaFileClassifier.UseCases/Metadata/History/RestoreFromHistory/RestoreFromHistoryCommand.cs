using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.History;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.Metadata.History.RestoreFromHistory;

/// <summary>
/// Works out what <see cref="RestoreFromHistoryCommand"/> would do now, for the question before it (D1167).
/// </summary>
/// <param name="ItemId">The item.</param>
/// <param name="OperationId">The operation of the history entry.</param>
/// <param name="Target">Which values.</param>
public sealed record PreviewHistoryRestoreQuery(Id<MediaItem> ItemId, Id<MetadataOperation> OperationId, HistoryRestoreTarget Target)
    : IRequest<HistoryRestorePreview?>;

/// <summary>
/// Puts a field, the tags or all values of an item back to what they were before a change (MFC-530). The restore is an
/// entry of its own: <see cref="UndoOperation.UndoMetadataOperationCommand"/> with its ID undoes it. The answer is
/// <see langword="null"/> if the entry isn't in the history any more. A RAW file that was paired with a picture meanwhile
/// isn't restored: the answer names the picture, and the view has to load again.
/// </summary>
/// <param name="ItemId">The item.</param>
/// <param name="OperationId">The operation of the history entry.</param>
/// <param name="Target">Which values.</param>
public sealed record RestoreFromHistoryCommand(Id<MediaItem> ItemId, Id<MetadataOperation> OperationId, HistoryRestoreTarget Target)
    : IRequest<HistoryRestoreResult?>;

/// <summary>
/// Handles the restore requests.
/// </summary>
/// <param name="session">The open library.</param>
/// <param name="publisher">Tells the views about the change.</param>
public sealed class RestoreFromHistoryHandlers(ILibrarySession session, IPublisher publisher)
    : IRequestHandler<PreviewHistoryRestoreQuery, HistoryRestorePreview?>,
        IRequestHandler<RestoreFromHistoryCommand, HistoryRestoreResult?>
{
    /// <inheritdoc />
    public async Task<HistoryRestorePreview?> Handle(PreviewHistoryRestoreQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return session.Current is { } library
            ? await library.MetadataHistory.PreviewRestoreAsync(request.ItemId, request.OperationId, request.Target, cancellationToken).ConfigureAwait(false)
            : null;
    }

    /// <inheritdoc />
    public async Task<HistoryRestoreResult?> Handle(RestoreFromHistoryCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library)
        {
            return null;
        }

        var result = await library.MetadataHistory.RestoreAsync(request.ItemId, request.OperationId, request.Target, cancellationToken).ConfigureAwait(false);
        if (result is { Keys.Count: > 0 })
        {
            var fields = result.Keys.Select(key => key.Field).OfType<DescriptiveField>().ToHashSet();
            var custom = result.Keys.Select(key => key.CustomField).OfType<Guid>().Select(id => new Id<CustomField>(id)).ToHashSet();
            var change = (fields.Count > 0 ? ItemMetadataChange.Fields : 0)
                | (result.Keys.Any(key => key.Tag is not null) ? ItemMetadataChange.Tags : 0)
                | (custom.Count > 0 ? ItemMetadataChange.CustomFields : 0);

            // It's written, so the views hear about it even if the caller gives up now.
            await publisher.Publish(new ItemsMetadataChanged([request.ItemId], change) { Fields = fields, CustomFields = custom }, CancellationToken.None)
                .ConfigureAwait(false);
        }

        return result;
    }
}
