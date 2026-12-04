using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.Review.ReviewGridSettings;

/// <summary>
/// The review grid's page size and tile width, remembered per library (E08-S04, D635).
/// </summary>
/// <param name="PageSize">Queue items per page.</param>
/// <param name="TileSize">Tile width in device-independent pixels.</param>
public sealed record ReviewGridPreferences(int PageSize, int TileSize);

/// <summary>
/// Gets the open library's review grid preferences, or <see langword="null"/> when no library is open.
/// </summary>
public sealed record GetReviewGridPreferencesQuery : IRequest<ReviewGridPreferences?>;

/// <summary>
/// Remembers the review grid preferences in the open library. Does nothing when no library is open or nothing changed.
/// </summary>
/// <param name="Preferences">The preferences.</param>
public sealed record SetReviewGridPreferencesCommand(ReviewGridPreferences Preferences) : IRequest;

/// <summary>
/// Handles <see cref="GetReviewGridPreferencesQuery"/> and <see cref="SetReviewGridPreferencesCommand"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
public sealed class ReviewGridSettingsHandlers(ILibrarySession session)
    : IRequestHandler<GetReviewGridPreferencesQuery, ReviewGridPreferences?>, IRequestHandler<SetReviewGridPreferencesCommand>
{
    /// <inheritdoc />
    public Task<ReviewGridPreferences?> Handle(GetReviewGridPreferencesQuery request, CancellationToken cancellationToken) =>
        Task.FromResult(session.Current?.Library.Settings is { } settings ? new ReviewGridPreferences(settings.ReviewPageSize, settings.ReviewTileSize) : null);

    /// <inheritdoc />
    public async Task Handle(SetReviewGridPreferencesCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.Preferences.PageSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.Preferences.TileSize);

        if (session.Current is not { } open
            || (open.Library.Settings.ReviewPageSize == request.Preferences.PageSize && open.Library.Settings.ReviewTileSize == request.Preferences.TileSize))
        {
            return;
        }

        await open.UpdateSettingsAsync(
            settings => settings with { ReviewPageSize = request.Preferences.PageSize, ReviewTileSize = request.Preferences.TileSize },
            cancellationToken).ConfigureAwait(false);
    }
}
