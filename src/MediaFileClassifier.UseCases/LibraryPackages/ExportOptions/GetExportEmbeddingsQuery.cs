using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediatR;

namespace MediaFileClassifier.UseCases.LibraryPackages.ExportOptions;

/// <summary>
/// Counts the embeddings of the items an export of this scope would hold (E07-S08-T02), to size it.
/// </summary>
/// <param name="Scope">What is exported.</param>
/// <param name="FolderIds">The folders, for <see cref="PackageScope.Folders"/>.</param>
/// <param name="ItemIds">The items, for <see cref="PackageScope.Selection"/>.</param>
public sealed record GetExportEmbeddingsQuery(
    PackageScope Scope,
    IReadOnlyList<Id<IndexedFolder>>? FolderIds = null,
    IReadOnlyList<Id<MediaItem>>? ItemIds = null) : IRequest<IReadOnlyList<EmbeddingModelRows>>;

/// <summary>
/// Handles <see cref="GetExportEmbeddingsQuery"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
public sealed class GetExportEmbeddingsQueryHandler(ILibrarySession session) : IRequestHandler<GetExportEmbeddingsQuery, IReadOnlyList<EmbeddingModelRows>>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<EmbeddingModelRows>> Handle(GetExportEmbeddingsQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (session.Current is not { } library)
        {
            return [];
        }

        return request.Scope switch
        {
            PackageScope.Folders => await library.Embeddings.GetModelRowCountsAsync(request.FolderIds ?? [], null, cancellationToken).ConfigureAwait(false),
            PackageScope.Selection => await library.Embeddings.GetModelRowCountsAsync(null, request.ItemIds ?? [], cancellationToken).ConfigureAwait(false),
            _ => await library.Embeddings.GetModelRowCountsAsync(null, null, cancellationToken).ConfigureAwait(false),
        };
    }
}
