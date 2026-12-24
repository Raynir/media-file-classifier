using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Hashing;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;

namespace MediaFileClassifier.UseCases.Maintenance.RedoPictures;

/// <summary>
/// Redoes one picture that was imported while its format couldn't be decoded, e.g. a HEIC photo without the Windows
/// extensions (E03-S08), its perceptual hash included.
/// </summary>
/// <param name="files">Reads the file.</param>
/// <param name="formats">Detects the file's format.</param>
/// <param name="thumbnails">Makes and stores the thumbnails.</param>
/// <param name="hasher">Computes the perceptual hash.</param>
/// <param name="services">Finds the automatic-analysis batcher.</param>
public sealed class RedoPictureStage(
    IMediaFileSource files,
    IMediaFormatRegistry formats,
    IThumbnailCache thumbnails,
    IMediaHasher hasher,
    IServiceProvider services)
    : RedoItemStage(files, formats, thumbnails, services)
{
    /// <inheritdoc />
    public override string Stage => MaintenanceJobs.PictureRedoStage;

    /// <inheritdoc />
    protected override MediaType Kind => MediaType.Image;

    /// <inheritdoc />
    protected override bool IsDecoderMissing(ExtractionWarning warning)
    {
        ArgumentNullException.ThrowIfNull(warning);

        return warning.Code == ThumbnailWarnings.ThumbnailDecoderUnavailable;
    }

    /// <inheritdoc />
    protected override async Task CompleteAsync(IOpenLibrary library, MediaItem item, FileLocation location, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(item);

        // Without a full hash yet, its own background job is still to come and computes both.
        if (item.Hashes.ContentHash is null || item.Hashes.PerceptualHash is not null)
        {
            return;
        }

        var hashes = await hasher.ComputeMissingAsync(location, item.SizeBytes, item.MediaType, item.Hashes, cancellationToken).ConfigureAwait(false);

        // Decoding takes a while: the item is loaded again, so a status that changed meanwhile isn't written back.
        if (await library.Items.GetAsync(item.Id, cancellationToken).ConfigureAwait(false) is { } current
            && current.Hashes.ContentHash == hashes.ContentHash)
        {
            current.SetHashes(hashes);
            await library.Items.UpdateAsync(current, cancellationToken).ConfigureAwait(false);
        }
    }
}
