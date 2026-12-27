using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.Metadata;
using MediaFileClassifier.UseCases.Metadata.UndoBulkEdit;
using MediatR;

namespace MediaFileClassifier.UseCases.CustomFields;

/// <summary>
/// What every change of custom fields shares: it waits for no import, a library switch stops it, which leaves everything
/// as it was, and what changed is published.
/// </summary>
/// <param name="session">The library session.</param>
/// <param name="publisher">Publishes the changes.</param>
/// <param name="imports">The running import.</param>
/// <param name="work">The work a library switch asks about.</param>
/// <param name="bulkUndo">The last bulk edit, whose undo would put old values back.</param>
public sealed class CustomFieldChanges(ILibrarySession session, IPublisher publisher, PackageImports imports, LibraryWorkRegistry work, BulkUndoStore bulkUndo)
{
    /// <summary>
    /// Runs a change of the open library.
    /// </summary>
    /// <param name="operationId">The operation, if the change can be undone.</param>
    /// <param name="change">Makes the change, or returns the reason it's refused.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="keepsValues">Tells, once the change is made, that no item got another value, as when a choice is renamed.</param>
    /// <returns>The outcome.</returns>
    internal async Task<CustomFieldResult> RunAsync(
        Id<MetadataOperation>? operationId,
        Func<IOpenLibrary, CancellationToken, Task<(CustomFieldResult? Refused, CustomFieldChangeResult? Change)>> change,
        CancellationToken cancellationToken,
        Func<bool>? keepsValues = null)
    {
        if (session.Current is not { } library)
        {
            return new CustomFieldResult(CustomFieldErrorCode.NotFound);
        }

        if (imports.Progress is not null)
        {
            return new CustomFieldResult(CustomFieldErrorCode.ImportRunning);
        }

        using var running = work.Begin(library, LibraryWorkKind.BulkAction, cancellationToken);
        var (refused, result) = await change(library, running.Token).ConfigureAwait(false);
        if (refused is not null || result is null)
        {
            return refused ?? new CustomFieldResult(CustomFieldErrorCode.NotFound);
        }

        if (result.Status != CustomFieldChangeStatus.Done)
        {
            var error = result.Status switch
            {
                CustomFieldChangeStatus.DoesNotFit => CustomFieldErrorCode.DoesNotFit,
                CustomFieldChangeStatus.ChangedSince => CustomFieldErrorCode.ChangedSince,
                _ => CustomFieldErrorCode.NotFound,
            };
            return new CustomFieldResult(error) { FieldId = result.FieldId, Check = result.Check };
        }

        if (result.ChangedItemIds.Count > 0 && keepsValues?.Invoke() != true)
        {
            // It puts the whole user layer back, custom values included, which would undo this change without a word.
            bulkUndo.Take();
        }

        await publisher.Publish(new CustomFieldsChanged(), CancellationToken.None).ConfigureAwait(false);
        if (result.ChangedItemIds.Count > 0)
        {
            await publisher.Publish(
                new ItemsMetadataChanged(result.ChangedItemIds, ItemMetadataChange.CustomFields) { CustomFields = result.FieldId is { } id ? new HashSet<Id<CustomField>> { id } : new HashSet<Id<CustomField>>() },
                CancellationToken.None).ConfigureAwait(false);
        }

        return new CustomFieldResult
        {
            FieldId = result.FieldId,
            OperationId = operationId,
            ChangedItems = result.ChangedItemIds.Count,
            SkippedItems = result.SkippedItems,
        };
    }
}
