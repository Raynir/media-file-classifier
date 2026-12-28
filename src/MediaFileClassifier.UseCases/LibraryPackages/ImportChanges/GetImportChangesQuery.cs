using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.LibraryPackages.ImportChanges;

/// <summary>
/// Counts what changed since a metadata import, which Undo would lose (MFC-494). A removed tag or cleared value may not
/// be counted, so the Undo dialog always says that removals are undone too.
/// </summary>
/// <param name="ImportId">The import.</param>
public sealed record GetImportChangesQuery(Guid ImportId) : IRequest<ImportChangeCounts?>;

/// <summary>
/// What changed since an import.
/// </summary>
/// <param name="EditedItems">Items the user edited.</param>
/// <param name="AnalysisResults">New analysis results.</param>
/// <param name="ItemsAdded">Items added.</param>
/// <param name="ItemsRemoved">Items removed.</param>
/// <param name="CollectionsChanged">Collections created, deleted or changed.</param>
/// <param name="CustomFieldsChanged">Custom fields created, deleted or changed, their choices included.</param>
public sealed record ImportChangeCounts(int EditedItems, int AnalysisResults, int ItemsAdded, int ItemsRemoved, int CollectionsChanged, int CustomFieldsChanged = 0)
{
    /// <summary>
    /// Gets how many changes there are in all.
    /// </summary>
    public int Total => EditedItems + AnalysisResults + ItemsAdded + ItemsRemoved + CollectionsChanged + CustomFieldsChanged;
}

/// <summary>
/// Handles <see cref="GetImportChangesQuery"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
public sealed class GetImportChangesQueryHandler(ILibrarySession session) : IRequestHandler<GetImportChangesQuery, ImportChangeCounts?>
{
    /// <inheritdoc />
    public async Task<ImportChangeCounts?> Handle(GetImportChangesQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (session.Current is not { } library
            || (await library.ImportReport.GetAsync(cancellationToken).ConfigureAwait(false))?.Import is not { } import
            || import.Id != request.ImportId
            || await library.ImportReport.GetItemChangesAsync(cancellationToken).ConfigureAwait(false) is not { } items)
        {
            return null;
        }

        var collections = import.Summary.Collections is { } before
            ? CollectionFingerprints.CountChanged(before, await CollectionFingerprints.ReadAsync(library.Collections, cancellationToken).ConfigureAwait(false))
            : 0;
        var customFields = import.Summary.CustomFields is { } fields
            ? CollectionFingerprints.CountChanged(fields, await CustomFieldFingerprints.ReadAsync(library.CustomFields, cancellationToken).ConfigureAwait(false))
            : 0;
        return new ImportChangeCounts(items.EditedItems, items.AnalysisResults, items.ItemsAdded, items.ItemsRemoved, collections, customFields);
    }
}
