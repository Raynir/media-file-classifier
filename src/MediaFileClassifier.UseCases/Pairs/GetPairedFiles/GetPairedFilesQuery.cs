using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.Pairs.GetPairedFiles;

/// <summary>
/// Gets the RAW files hidden behind an item (E03-S08-T06), for its details.
/// </summary>
/// <param name="ItemId">The shown item.</param>
public sealed record GetPairedFilesQuery(Id<MediaItem> ItemId) : IRequest<IReadOnlyList<PairedFile>>;

/// <summary>
/// A RAW file hidden behind its picture.
/// </summary>
/// <param name="Id">Its item.</param>
/// <param name="FileName">The file name. The file is in the same folder as the picture.</param>
/// <param name="SizeBytes">The file size.</param>
/// <param name="IsMissing">Whether the file is no longer there.</param>
public sealed record PairedFile(Id<MediaItem> Id, string FileName, long SizeBytes, bool IsMissing);

/// <summary>
/// Handles <see cref="GetPairedFilesQuery"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
public sealed class GetPairedFilesQueryHandler(ILibrarySession session) : IRequestHandler<GetPairedFilesQuery, IReadOnlyList<PairedFile>>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<PairedFile>> Handle(GetPairedFilesQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (session.Current is not { } library)
        {
            return [];
        }

        var pairs = await library.Pairs.GetPairsAsync([request.ItemId], cancellationToken).ConfigureAwait(false);
        var items = await library.Items.GetByIdsAsync([.. pairs.Select(pair => pair.ItemId)], cancellationToken).ConfigureAwait(false);
        return
        [
            .. items
                .Where(item => item.Status != MediaItemStatus.Excluded)
                .OrderBy(item => item.FileName, StringComparer.OrdinalIgnoreCase)
                .Select(item => new PairedFile(item.Id, item.FileName, item.SizeBytes, item.Status == MediaItemStatus.Missing)),
        ];
    }
}
