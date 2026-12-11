using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.UseCases.Search.LoadReferenceImage;
using MediatR;

namespace MediaFileClassifier.UseCases.Search.History.LoadRecentSearchImage;

/// <summary>
/// Reads the stored picture of an image search from the history, to run the search again (E09-S08-T02, D778). The
/// recorder learns that the picture belongs to the entry, so running it again moves the entry to the top instead of
/// adding one for the smaller copy.
/// </summary>
/// <param name="ImageFile">The stored copy's file name.</param>
/// <param name="Name">The picture's file name, for the chip.</param>
/// <param name="MatchKey">The entry's match key.</param>
public sealed record LoadRecentSearchImageQuery(string ImageFile, string Name, string MatchKey) : IRequest<ReferenceImage?>;

/// <summary>
/// Handles <see cref="LoadRecentSearchImageQuery"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="images">Finds the stored pictures.</param>
/// <param name="sender">Checks the picture as a reference image.</param>
/// <param name="recorder">Learns which entry the picture belongs to.</param>
public sealed class LoadRecentSearchImageQueryHandler(ILibrarySession session, ISearchImageStore images, ISender sender, SearchHistoryRecorder recorder)
    : IRequestHandler<LoadRecentSearchImageQuery, ReferenceImage?>
{
    /// <inheritdoc />
    public async Task<ReferenceImage?> Handle(LoadRecentSearchImageQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library || images.Find(library.Layout, request.ImageFile) is not { } path)
        {
            return null;
        }

        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        var load = await sender.Send(new LoadReferenceImageQuery(bytes, request.Name), cancellationToken).ConfigureAwait(false);
        if (load.Image is { } image)
        {
            recorder.KnowPicture(image, request.MatchKey);
        }

        return load.Image;
    }
}
