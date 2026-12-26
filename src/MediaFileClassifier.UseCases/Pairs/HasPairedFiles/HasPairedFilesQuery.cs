using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.Pairs.HasPairedFiles;

/// <summary>
/// Gets whether any of the items has a RAW file hidden behind it (E03-S08), for dialogs that remove items (MFC-675).
/// </summary>
/// <param name="ItemIds">The items.</param>
public sealed record HasPairedFilesQuery(IReadOnlyCollection<Id<MediaItem>> ItemIds) : IRequest<bool>;

/// <summary>
/// Handles <see cref="HasPairedFilesQuery"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
public sealed class HasPairedFilesQueryHandler(ILibrarySession session) : IRequestHandler<HasPairedFilesQuery, bool>
{
    /// <inheritdoc />
    public async Task<bool> Handle(HasPairedFilesQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (session.Current is not { } library)
        {
            return false;
        }

        var pairs = await library.Pairs.GetPairsAsync(request.ItemIds, cancellationToken).ConfigureAwait(false);
        var items = await library.Items.GetByIdsAsync([.. pairs.Select(pair => pair.ItemId)], cancellationToken).ConfigureAwait(false);
        return items.Any(item => item.Status != MediaItemStatus.Excluded);
    }
}
