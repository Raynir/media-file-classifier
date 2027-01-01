using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.ViewModels.Dashboard;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Review.GetReviewProgress;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Dashboard;

/// <summary>
/// What review (E08) gives the dashboard: the items to review and the ones with new suggestions. The figures are those
/// of the navigation panel's entries.
/// </summary>
/// <param name="sender">Counts the review queues.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="services">Finds the pages that a click opens.</param>
public sealed class ReviewDashboard(ISender sender, Localizer localizer, IServiceProvider services) : IDashboardContributor
{
    /// <summary>The ID of the items to review row.</summary>
    public const string ReviewId = "review.pending";

    /// <summary>The ID of the new suggestions row.</summary>
    public const string SuggestionsId = "review.suggestions";

    /// <inheritdoc />
    public void Register(DashboardViewModel dashboard)
    {
        ArgumentNullException.ThrowIfNull(dashboard);

        dashboard.Add(new AttentionRow(
            ReviewId,
            "Dashboard_Review",
            500,
            AttentionSeverity.Information,
            token => LoadAsync(ReviewQueueScope.Library, "Dashboard_ToReview", token),
            () => Select(LibraryNavigation.PendingReviewKey),
            "Dashboard_Opens_List"));
        dashboard.Add(new AttentionRow(
            SuggestionsId,
            "Dashboard_Suggestions",
            600,
            AttentionSeverity.Information,
            token => LoadAsync(ReviewQueueScope.WithSuggestions, "Dashboard_WithSuggestions", token),
            () => Select(LibraryNavigation.NewSuggestionsKey),
            "Dashboard_Opens_List"));
    }

    // Through the navigation panel, so that its entry is selected too.
    private void Select(string entry) => services.GetService<NavigationPanelViewModel>()?.SelectEntry(LibraryNavigation.SectionKey, entry);

    private async Task<AttentionFigures?> LoadAsync(ReviewQueueScope scope, string key, CancellationToken cancellationToken)
    {
        var pending = (await sender.Send(new GetReviewProgressQuery(scope), cancellationToken)).Pending;
        return pending == 0 ? null : new AttentionFigures(localizer.Format($"{key}_{(pending == 1 ? "One" : "Other")}", Format.Number(pending)));
    }
}
