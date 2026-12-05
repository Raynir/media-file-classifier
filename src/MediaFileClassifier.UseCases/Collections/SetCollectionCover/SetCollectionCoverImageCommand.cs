using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Collections;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.Collections.SetCollectionCover;

/// <summary>
/// Uses an image from outside the library as a collection's cover (E11-S03-T03, D705). The image is not added to the
/// library: a small copy goes in the library's covers folder, and the original is only read. It replaces a pinned item,
/// and the previous custom copy is deleted.
/// </summary>
/// <param name="CollectionId">The collection.</param>
/// <param name="SourcePath">The image file.</param>
/// <returns>Whether the cover was set, or why not; the cover stays as it was on a problem.</returns>
public sealed record SetCollectionCoverImageCommand(Id<Collection> CollectionId, string SourcePath) : IRequest<SetCollectionCoverImageResult>;

/// <summary>
/// The outcome of <see cref="SetCollectionCoverImageCommand"/>.
/// </summary>
/// <param name="IsSet">Whether the cover was set.</param>
/// <param name="Problem">Why the image can't be used, or <see langword="null"/> when it was set or the collection is gone.</param>
public sealed record SetCollectionCoverImageResult(bool IsSet, CoverImageProblem? Problem = null);

/// <summary>
/// Handles <see cref="SetCollectionCoverImageCommand"/> for the open library and publishes <see cref="CollectionsChanged"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="covers">Stores the cover images.</param>
/// <param name="publisher">Publishes the change.</param>
public sealed class SetCollectionCoverImageCommandHandler(ILibrarySession session, ICollectionCoverStore covers, IPublisher publisher)
    : IRequestHandler<SetCollectionCoverImageCommand, SetCollectionCoverImageResult>
{
    /// <inheritdoc />
    public async Task<SetCollectionCoverImageResult> Handle(SetCollectionCoverImageCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library)
        {
            return new(IsSet: false);
        }

        bool set;
        await CoverGate.Lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string fileName;
            try
            {
                fileName = await covers.SaveAsync(library.Layout, request.SourcePath, cancellationToken).ConfigureAwait(false);
            }
            catch (CoverImageException ex)
            {
                return new(IsSet: false, ex.Problem);
            }

            set = await library.Collections.SetCoverFileAsync(request.CollectionId, fileName, cancellationToken).ConfigureAwait(false);

            // The replaced copy, or the new one if the collection was deleted meanwhile, is now unused.
            try
            {
                covers.DeleteUnused(library.Layout, await library.Collections.GetCoverFilesAsync(CancellationToken.None).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The cover is saved; a later change removes what is left.
                _ = ex;
            }
        }
        finally
        {
            CoverGate.Lock.Release();
        }

        if (set)
        {
            await publisher.Publish(new CollectionsChanged(CollectionChange.Collections, [request.CollectionId], []), CancellationToken.None).ConfigureAwait(false);
        }

        return new(set);
    }
}
