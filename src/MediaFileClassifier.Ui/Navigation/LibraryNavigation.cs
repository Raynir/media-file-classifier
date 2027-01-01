using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Review;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediaFileClassifier.UseCases.Duplicates.GetDuplicateStatistics;
using MediaFileClassifier.UseCases.Review.GetReviewProgress;
using MediatR;

namespace MediaFileClassifier.Ui.Navigation;

/// <summary>
/// The Library section (E13-S02-T02): Dashboard (E15-S05-T01, D1360), All media, Recently imported (D053) and Favorites (E11-S01), with their counts.
/// Pending review (E08-S01-T04) counts the analysed items waiting in the review queue, and New suggestions (E08-S06-T04)
/// the items with a pending AI suggestion or a staged run.
/// </summary>
public sealed class LibraryNavigation : INavigationContributor
{
    /// <summary>The section key.</summary>
    public const string SectionKey = "library";

    /// <summary>The key of the Dashboard entry (E15-S05-T01).</summary>
    public const string DashboardKey = "dashboard";

    /// <summary>The key of the All media entry.</summary>
    public const string AllMediaKey = "all";

    /// <summary>The key of the Recently imported entry.</summary>
    public const string RecentlyImportedKey = "recent";

    /// <summary>The key of the Favorites entry.</summary>
    public const string FavoritesKey = "favorites";

    /// <summary>
    /// The key of the Pending review entry (E08-S01-T04).
    /// </summary>
    public const string PendingReviewKey = "pending-review";

    /// <summary>
    /// The key of the New suggestions entry (E08-S06-T04).
    /// </summary>
    public const string NewSuggestionsKey = "new-suggestions";

    /// <summary>
    /// The key of the Duplicates entry (E12-S05-T03).
    /// </summary>
    public const string DuplicatesKey = "duplicates";

    /// <summary>
    /// The key of the Tags entry (E07-S05-T01).
    /// </summary>
    public const string TagsKey = "tags";

    private readonly ISender sender;
    private readonly TimeProvider clock;
    private readonly PendingReviewCount? pendingCount;
    private readonly NavigationEntry allMedia;
    private readonly NavigationEntry recentlyImported;
    private readonly NavigationEntry favorites;
    private readonly NavigationEntry pendingReview;
    private readonly NavigationEntry newSuggestions;
    private readonly NavigationEntry duplicates;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryNavigation"/> class.
    /// </summary>
    /// <param name="sender">Sends the count queries.</param>
    /// <param name="clock">The clock, for Recently imported.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="pages">Opens the Duplicates and Review pages and the New suggestions queue, or <c>null</c> when the entries have nothing to open.</param>
    /// <param name="pendingCount">Receives the Pending review count for the review command, or <c>null</c>.</param>
    public LibraryNavigation(ISender sender, TimeProvider clock, Localizer localizer, BrowserPages? pages = null, PendingReviewCount? pendingCount = null)
    {
        ArgumentNullException.ThrowIfNull(localizer);

        this.sender = sender;
        this.clock = clock;
        this.pendingCount = pendingCount;
        Section = new NavigationSection(SectionKey, localizer.Get("Navigation_Library"), order: 0);
        allMedia = new NavigationEntry(AllMediaKey, localizer.Get("Navigation_AllMedia"), "Icon.Library", BrowseScope.All);
        recentlyImported = new NavigationEntry(RecentlyImportedKey, localizer.Get("Navigation_RecentlyImported"), "Icon.Status.Pending", BrowseScope.RecentlyImported);
        favorites = new NavigationEntry(FavoritesKey, localizer.Get("Navigation_Favorites"), "Icon.Favorite", BrowseScope.Favorites);
        pendingReview = new NavigationEntry(PendingReviewKey, localizer.Get("Navigation_PendingReview"), "Icon.Review", scope: null)
        {
            Open = pages is null ? null : pages.ShowReview,
            HidesZeroCount = true,
        };
        newSuggestions = new NavigationEntry(NewSuggestionsKey, localizer.Get("Navigation_NewSuggestions"), "Icon.Provenance.NewSuggestion", scope: null)
        {
            Open = pages is null ? null : pages.ShowNewSuggestions,
            HidesZeroCount = true,
        };
        duplicates = new NavigationEntry(DuplicatesKey, localizer.Get("Navigation_Duplicates"), "Icon.Duplicates", scope: null)
        {
            Open = pages is null ? null : pages.ShowDuplicates,
            HidesZeroCount = true,
        };
        Section.Entries.Add(new NavigationEntry(DashboardKey, localizer.Get("Navigation_Dashboard"), "Icon.Dashboard", scope: null)
        {
            Open = pages is null ? null : pages.ShowDashboard,
        });
        Section.Entries.Add(allMedia);
        Section.Entries.Add(recentlyImported);
        Section.Entries.Add(favorites);
        Section.Entries.Add(pendingReview);
        Section.Entries.Add(newSuggestions);
        Section.Entries.Add(duplicates);
        Section.Entries.Add(new NavigationEntry(TagsKey, localizer.Get("Navigation_Tags"), "Icon.Tag", scope: null)
        {
            Open = pages is null ? null : pages.ShowTags,
        });
    }

    /// <inheritdoc />
    public NavigationSection Section { get; }

    /// <inheritdoc />
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        allMedia.Count = await sender.Send(new CountLibraryItemsQuery(BrowseScope.All.ToFilter(now)), cancellationToken);
        recentlyImported.Count = await sender.Send(new CountLibraryItemsQuery(BrowseScope.RecentlyImported.ToFilter(now)), cancellationToken);
        favorites.Count = await sender.Send(new CountLibraryItemsQuery(BrowseScope.Favorites.ToFilter(now)), cancellationToken);
        pendingReview.Count = (await sender.Send(new GetReviewProgressQuery(ReviewQueueScope.Library), cancellationToken)).Pending;
        pendingCount?.Set(pendingReview.Count ?? 0);
        newSuggestions.Count = (await sender.Send(new GetReviewProgressQuery(ReviewQueueScope.WithSuggestions), cancellationToken)).Pending;
        duplicates.Count = (await sender.Send(new GetDuplicateStatisticsQuery(), cancellationToken)).OpenGroups;
    }
}
