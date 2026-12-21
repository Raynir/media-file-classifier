using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.LibraryPackages.ExportOptions;

/// <summary>
/// Reads what the export dialog offers (E07-S08-T02): the open library's name, items, folders, embedding models and
/// the number of collections and saved searches.
/// </summary>
public sealed record GetExportOptionsQuery : IRequest<ExportLibraryInfo?>;

/// <summary>
/// What the export dialog offers.
/// </summary>
/// <param name="LibraryName">The library's name, for the suggested file name.</param>
/// <param name="ItemCount">Items that aren't excluded.</param>
/// <param name="Folders">The indexed folders.</param>
/// <param name="Models">The models that have embeddings, with the whole library's row counts.</param>
/// <param name="CollectionCount">Number of collections.</param>
/// <param name="SavedSearchCount">Number of saved searches.</param>
public sealed record ExportLibraryInfo(
    string LibraryName,
    int ItemCount,
    IReadOnlyList<ExportFolderInfo> Folders,
    IReadOnlyList<ExportModelInfo> Models,
    int CollectionCount,
    int SavedSearchCount)
{
    /// <summary>
    /// Gets the items in offline folders, whose metadata is still exported.
    /// </summary>
    public int OfflineItemCount => Folders.Where(folder => folder.IsOffline).Sum(folder => folder.ItemCount);
}

/// <summary>
/// An indexed folder in the export dialog.
/// </summary>
/// <param name="Id">The folder.</param>
/// <param name="Label">The last segment of its path.</param>
/// <param name="ItemCount">Items that aren't excluded.</param>
/// <param name="IsOffline">Whether the folder is offline.</param>
public sealed record ExportFolderInfo(Id<IndexedFolder> Id, string Label, int ItemCount, bool IsOffline);

/// <summary>
/// An embedding model in the export dialog.
/// </summary>
/// <param name="Id">The model.</param>
/// <param name="Name">Its name.</param>
/// <param name="Rows">Stored vectors of the whole library.</param>
/// <param name="Dimension">Length of its vectors.</param>
/// <param name="IsActive">Whether it is the library's active search model.</param>
public sealed record ExportModelInfo(Id<ModelRegistration> Id, string Name, int Rows, int Dimension, bool IsActive);

/// <summary>
/// Handles <see cref="GetExportOptionsQuery"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
public sealed class GetExportOptionsQueryHandler(ILibrarySession session) : IRequestHandler<GetExportOptionsQuery, ExportLibraryInfo?>
{
    /// <summary>
    /// Makes the dialog's data from what the library stores.
    /// </summary>
    /// <param name="name">The library's name.</param>
    /// <param name="folders">The indexed folders.</param>
    /// <param name="counts">Items per folder and status.</param>
    /// <param name="registrations">The registered models.</param>
    /// <param name="rows">Vector counts per model for the whole library.</param>
    /// <param name="activeModel">The active search model.</param>
    /// <param name="collections">Number of collections.</param>
    /// <param name="savedSearches">Number of saved searches.</param>
    /// <returns>The dialog's data.</returns>
    public static ExportLibraryInfo Build(
        string name,
        IEnumerable<IndexedFolder> folders,
        IEnumerable<FolderItemCount> counts,
        IEnumerable<ModelRegistration> registrations,
        IEnumerable<EmbeddingModelRows> rows,
        Id<ModelRegistration>? activeModel,
        int collections,
        int savedSearches)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(counts);
        ArgumentNullException.ThrowIfNull(registrations);
        ArgumentNullException.ThrowIfNull(rows);

        var live = counts.Where(count => count.Status != MediaItemStatus.Excluded).ToLookup(count => count.FolderId, count => count.Count);
        var infos = folders
            .Select(folder => new ExportFolderInfo(folder.Id, Label(folder.DisplayPath), live[folder.Id].Sum(), folder.Status == FolderStatus.Offline))
            .OrderBy(folder => folder.Label, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var names = registrations.ToDictionary(model => model.Id);
        var withRows = rows.Where(row => row.Rows > 0).ToList();

        // With no active search model, the only model that has embeddings counts as the active one (the writer does the same).
        activeModel ??= withRows.Count == 1 ? withRows[0].ModelId : null;
        var models = rows
            .Where(row => row.Rows > 0)
            .Select(row => new ExportModelInfo(
                row.ModelId,
                names.TryGetValue(row.ModelId, out var model) ? model.ModelName : row.ModelId.ToString()!,
                row.Rows,
                row.Dimension,
                row.ModelId == activeModel))
            .OrderByDescending(model => model.IsActive)
            .ThenBy(model => model.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        return new ExportLibraryInfo(name, infos.Sum(folder => folder.ItemCount), infos, models, collections, savedSearches);
    }

    /// <inheritdoc />
    public async Task<ExportLibraryInfo?> Handle(GetExportOptionsQuery request, CancellationToken cancellationToken)
    {
        if (session.Current is not { } library)
        {
            return null;
        }

        var folders = await IndexedFolders.GetActiveAsync(library, cancellationToken).ConfigureAwait(false);
        var counts = await library.Items.CountByFolderAsync(cancellationToken).ConfigureAwait(false);
        var registrations = await library.Models.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var rows = await library.Embeddings.GetModelRowCountsAsync(null, null, cancellationToken).ConfigureAwait(false);
        var collections = await library.Collections.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var searches = await library.SavedSearches.GetAllAsync(cancellationToken).ConfigureAwait(false);
        return Build(
            library.Library.Name,
            folders,
            counts,
            registrations,
            rows,
            library.Library.Settings.ActiveSearchModelId,
            collections.Count,
            searches.Count);
    }

    private static string Label(string path)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        return Path.GetFileName(trimmed) is { Length: > 0 } name ? name : trimmed;
    }
}
