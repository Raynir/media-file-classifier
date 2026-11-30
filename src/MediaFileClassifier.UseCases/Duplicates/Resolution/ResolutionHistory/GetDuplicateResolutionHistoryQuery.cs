using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediatR;

namespace MediaFileClassifier.UseCases.Duplicates.Resolution.ResolutionHistory;

/// <summary>
/// Gets a page of the duplicate resolution log, newest first (E12-S04-T06, the History of the Duplicates view): each
/// entry with what happened to every member and the path its file had then, so moved-to-trash files can be found.
/// </summary>
/// <param name="Offset">Entries to skip.</param>
/// <param name="Limit">Most entries to return.</param>
public sealed record GetDuplicateResolutionHistoryQuery(int Offset = 0, int Limit = GetDuplicateResolutionHistoryQuery.PageSize)
    : IRequest<DuplicateResolutionHistory>
{
    /// <summary>
    /// The entries the History loads at a time.
    /// </summary>
    public const int PageSize = 100;
}

/// <summary>
/// A page of the resolution log.
/// </summary>
/// <param name="Entries">The entries, newest first, each with its members, the keeper first.</param>
/// <param name="TotalCount">How many entries the log has.</param>
public sealed record DuplicateResolutionHistory(IReadOnlyList<DuplicateResolutionEntry> Entries, int TotalCount)
{
    /// <summary>
    /// Gets the history of no library.
    /// </summary>
    public static DuplicateResolutionHistory Empty { get; } = new([], 0);
}

/// <summary>
/// Handles <see cref="GetDuplicateResolutionHistoryQuery"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
public sealed class GetDuplicateResolutionHistoryQueryHandler(ILibrarySession session)
    : IRequestHandler<GetDuplicateResolutionHistoryQuery, DuplicateResolutionHistory>
{
    /// <inheritdoc />
    public async Task<DuplicateResolutionHistory> Handle(GetDuplicateResolutionHistoryQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegative(request.Offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.Limit);

        if (session.Current is not { } library)
        {
            return DuplicateResolutionHistory.Empty;
        }

        var entries = await library.DuplicateResolutions.GetPageAsync(request.Offset, request.Limit, cancellationToken).ConfigureAwait(false);
        var total = await library.DuplicateResolutions.CountAsync(cancellationToken).ConfigureAwait(false);
        return new DuplicateResolutionHistory(entries, total);
    }
}
