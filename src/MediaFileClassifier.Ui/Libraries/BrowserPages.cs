using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.Review;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Ui.ViewModels.Duplicates;
using MediaFileClassifier.Ui.ViewModels.Review;

namespace MediaFileClassifier.Ui.Libraries;

/// <summary>
/// Swaps the main content area between the media browser and pages that take its place, such as Duplicates
/// (E12-S05-T03), the Review page (E08-S01-T04) and the re-analysis comparison (E08-S06-T01). The navigation panel
/// picks the page; picking a scope entry, or opening another library, brings the browser back.
/// </summary>
/// <param name="regions">The shell's regions.</param>
/// <param name="duplicates">The Duplicates view model.</param>
/// <param name="grid">Gets the media browser.</param>
/// <param name="review">The Review page view model.</param>
/// <param name="runComparison">Creates a re-analysis comparison, or <see langword="null"/> when it isn't offered.</param>
public sealed class BrowserPages(
    ShellRegions regions,
    DuplicatesViewModel duplicates,
    Func<ThumbnailGridViewModel> grid,
    ReviewPageViewModel review,
    Func<RunComparisonViewModel>? runComparison = null)
    : IRunComparisonHost
{
    private ViewModelBase? replaced;
    private ViewModelBase? beforeComparison;

    /// <summary>
    /// Gets a value indicating whether the Duplicates view is in the main content area.
    /// </summary>
    public bool IsDuplicatesShown => ReferenceEquals(regions.Browser, duplicates);

    /// <summary>
    /// Gets a value indicating whether the Review page is in the main content area.
    /// </summary>
    public bool IsReviewShown => ReferenceEquals(regions.Browser, review);

    /// <summary>
    /// Gets a value indicating whether a re-analysis comparison is in the main content area.
    /// </summary>
    public bool IsRunComparisonShown => regions.Browser is RunComparisonViewModel;

    /// <summary>
    /// Shows the Review page in place of the media browser, and loads it (E08-S01-T04).
    /// </summary>
    public void ShowReview()
    {
        if (!LeaveRunComparison(ShowReview))
        {
            return;
        }

        if (!IsReviewShown)
        {
            if (IsDuplicatesShown)
            {
                duplicates.Deactivate();
            }
            else
            {
                replaced = regions.Browser;
            }

            regions.Browser = review;
        }

        _ = review.ActivateAsync();
    }

    /// <summary>
    /// Shows the Duplicates view in place of the media browser, and loads it.
    /// </summary>
    public void ShowDuplicates()
    {
        if (!LeaveRunComparison(ShowDuplicates))
        {
            return;
        }

        if (!IsDuplicatesShown)
        {
            if (IsReviewShown)
            {
                review.Deactivate();
            }
            else
            {
                replaced = regions.Browser;
            }

            regions.Browser = duplicates;
        }

        _ = duplicates.ActivateAsync();
    }

    /// <summary>
    /// Puts the media browser back if a page took its place.
    /// </summary>
    public void ShowBrowser()
    {
        if (!LeaveRunComparison(ShowBrowser))
        {
            return;
        }

        if (IsReviewShown)
        {
            review.Deactivate();
        }
        else if (IsDuplicatesShown)
        {
            duplicates.Deactivate();
        }
        else
        {
            return;
        }

        regions.Browser = replaced ?? grid();
        replaced = null;
    }

    /// <inheritdoc />
    public void ShowRunComparison(Id<MediaItem> itemId)
    {
        if (runComparison is null)
        {
            return;
        }

        if (!LeaveRunComparison(() => ShowRunComparison(itemId)))
        {
            return;
        }

        var page = runComparison();
        beforeComparison = regions.Browser;
        regions.Browser = page;
        _ = page.OpenAsync(itemId, () => Close(page));
    }

    /// <summary>
    /// Opens the New suggestions queue (E08-S06-T04): the comparison, stepping through every item with a pending suggestion
    /// or a staged run. It takes the browser's place like a single comparison, and closing it brings back what was shown.
    /// </summary>
    public void ShowNewSuggestions()
    {
        if (runComparison is null || regions.Browser is RunComparisonViewModel { IsQueue: true })
        {
            return;
        }

        if (!LeaveRunComparison(ShowNewSuggestions))
        {
            return;
        }

        var page = runComparison();
        beforeComparison = regions.Browser;
        regions.Browser = page;
        _ = page.OpenQueueAsync(() => Close(page));
    }

    // Esc, ✕ or the link back: what was shown before comes back, and the browser takes the keyboard focus again.
    private void Close(RunComparisonViewModel page)
    {
        if (!ReferenceEquals(regions.Browser, page))
        {
            return;
        }

        CloseRunComparison();
        (regions.Browser as ThumbnailGridViewModel)?.RequestFocus();
    }

    // A comparison with choices not applied asks Save / Discard / Stay first (D407); the page that replaces it comes
    // once the user chose to go on. Stay keeps the comparison.
    private bool LeaveRunComparison(Action then)
    {
        if (regions.Browser is not RunComparisonViewModel { HasPendingChoices: true } page)
        {
            CloseRunComparison();
            return true;
        }

        _ = LeaveAsync(page, then);
        return false;
    }

    private async Task LeaveAsync(RunComparisonViewModel page, Action then)
    {
        if (await page.ConfirmLeaveAsync() && ReferenceEquals(regions.Browser, page))
        {
            CloseRunComparison();
            then();
        }
    }

    private void CloseRunComparison()
    {
        if (regions.Browser is not RunComparisonViewModel page)
        {
            return;
        }

        regions.Browser = beforeComparison ?? grid();
        beforeComparison = null;
        page.Dispose();
    }
}
