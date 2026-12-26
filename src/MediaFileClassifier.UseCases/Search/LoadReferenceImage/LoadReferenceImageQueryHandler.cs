using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Images;
using MediatR;

namespace MediaFileClassifier.UseCases.Search.LoadReferenceImage;

/// <summary>
/// Handles <see cref="LoadReferenceImageQuery"/>: the format is detected from the content, like an import (D010), and
/// any still or animated MVP image is accepted. The embedding model uses an animation's first frame.
/// </summary>
/// <param name="formats">The supported formats.</param>
/// <param name="converter">Converts the formats the models and the app can't show directly.</param>
public sealed class LoadReferenceImageQueryHandler(IMediaFormatRegistry formats, IImageConverter converter) : IRequestHandler<LoadReferenceImageQuery, ReferenceImageLoad>
{
    private const int MaxConvertedEdge = 2048;

    /// <inheritdoc />
    public async Task<ReferenceImageLoad> Handle(LoadReferenceImageQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Content.Length > LoadReferenceImageQuery.MaxBytes)
        {
            return new ReferenceImageLoad(null, ReferenceImageProblem.TooLarge);
        }

        if (request.Content.IsEmpty)
        {
            return new ReferenceImageLoad(null, ReferenceImageProblem.Unreadable);
        }

        var name = string.IsNullOrWhiteSpace(request.Name) ? "image" : request.Name.Trim();
        var bytes = request.Content.ToArray();
        using var content = new MemoryStream(bytes, writable: false);
        var detection = await formats.DetectAsync(content, DetectionName(name), cancellationToken).ConfigureAwait(false);
        if (detection is not { IsSupported: true, Handler: { } handler, MediaType: MediaType.Image or MediaType.AnimatedImage })
        {
            return new ReferenceImageLoad(null, ReferenceImageProblem.UnsupportedFormat);
        }

        try
        {
            // The picture stays in memory as long as the search, so one that has to be converted is also scaled down.
            var image = await Task.Run(() => converter.ConvertIfNeeded(bytes, MaxConvertedEdge, cancellationToken), cancellationToken).ConfigureAwait(false);
            return new ReferenceImageLoad(new ReferenceImage(new AiImage(image, handler.MimeType, name), name), ReferenceImageProblem.None);
        }
        catch (ImageDecoderUnavailableException)
        {
            return new ReferenceImageLoad(null, ReferenceImageProblem.UnsupportedFormat);
        }
        catch (InvalidDataException)
        {
            return new ReferenceImageLoad(null, ReferenceImageProblem.Unreadable);
        }
    }

    // Unlike an import, the content alone decides: a picture from a browser may be called "image.jfif" or have no
    // extension at all. Detection only reads files with a registered extension, so such a name borrows an image one.
    private string DetectionName(string name)
    {
        if (formats.IsCandidate(name))
        {
            return name;
        }

        var extension = formats.Handlers
            .Where(handler => handler.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            .SelectMany(handler => handler.Extensions)
            .FirstOrDefault();
        return extension is null ? name : "reference" + extension;
    }
}
