using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.History;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.Metadata.History.GetItemHistory;

/// <summary>
/// Reads a page of an item's edit history, newest first (MFC-530).
/// </summary>
/// <param name="ItemId">The item.</param>
/// <param name="Before">The <see cref="ItemHistoryPage.Next"/> of the page before, or <see langword="null"/> for the first page.</param>
/// <param name="Limit">The most entries to return.</param>
public sealed record GetItemHistoryQuery(Id<MediaItem> ItemId, long? Before = null, int Limit = GetItemHistoryQuery.DefaultLimit) : IRequest<ItemHistoryPage>
{
    /// <summary>
    /// The number of entries of a page.
    /// </summary>
    public const int DefaultLimit = 50;
}

/// <summary>
/// Handles <see cref="GetItemHistoryQuery"/>.
/// </summary>
/// <param name="session">The open library.</param>
public sealed class GetItemHistoryQueryHandler(ILibrarySession session) : IRequestHandler<GetItemHistoryQuery, ItemHistoryPage>
{
    /// <inheritdoc />
    public async Task<ItemHistoryPage> Handle(GetItemHistoryQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return session.Current is { } library
            ? await library.MetadataHistory.GetItemHistoryAsync(request.ItemId, request.Before, request.Limit, cancellationToken).ConfigureAwait(false)
            : new ItemHistoryPage([], null);
    }
}
