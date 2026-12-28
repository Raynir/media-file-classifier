using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.Review;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Ui.ViewModels.Duplicates;
using MediaFileClassifier.Ui.ViewModels.Import;
using MediaFileClassifier.Ui.ViewModels.Review;
using MediaFileClassifier.Ui.ViewModels.Tags;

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
/// <param name="importReport">The metadata import's report page, or <see langword="null"/> where there's none.</param>
/// <param name="tags">The Tags page (E07-S05), or <see langword="null"/> where there's none.</param>
/// <param name="singleReview">Single-item review (E08-S02), or <see langword="null"/> when it isn't offered.</param>
public sealed class BrowserPages(
    ShellRegions regions,
    DuplicatesViewModel duplicates,
    Func<ThumbnailGridViewModel> grid,
    ReviewPageViewModel review,
    Func<RunComparisonViewModel>? runComparison = null,
    Lazy<SingleReviewViewModel>? singleReview = null,
    Lazy<ImportReportViewModel>? importReport = null,
    Lazy<TagsViewModel>? tags = null)
    : IRunComparisonHost
{
    private ViewModelBase? beforeSingleReview;
    private bool singleReviewWired;
    private ViewModelBase? replaced;
    private ViewModelBase? beforeComparison;

    /// <summary>
    /// Gets a value indicating whether the Duplicates view is in the main content area.
    /// </summary>
    public bool IsDuplicatesShown => ReferenceEquals(regions.Browser, duplicates);

    /// <summary>
    /// Gets a value indicating whether the Tags page is in the main content area.
    /// </summary>
    public bool IsTagsShown => tags is { IsValueCreated: true } created && ReferenceEquals(regions.Browser, created.Value);

    /// <summary>
    /// Gets a value indicating whether the Review page is in the main content area.
    /// </summary>
    public bool IsReviewShown => ReferenceEquals(regions.Browser, review);

    /// <summary>
    /// Gets a value indicating whether a re-analysis comparison is in the main content area.
    /// </summary>
    public bool IsRunComparisonShown => regions.Browser is RunComparisonViewModel;

    /// <summary>
    /// Gets a value indicating whether Single review fills the window (E08-S02, D627).
    /// </summary>
    public bool IsSingleReviewShown => singleReview is { IsValueCreated: true } created && ReferenceEquals(regions.Browser, created.Value);

    /// <summary>
    /// Raised when the re-analysis comparison or the New suggestions queue closed, so the navigation panel can show
    /// what is in the main content area again.
    /// </summary>
    public event EventHandler? RunComparisonClosed;

    /// <summary>
    /// Gets a value indicating whether the report of the last metadata import is shown.
    /// </summary>
    public bool IsImportReportShown => importReport is { IsValueCreated: true } created && ReferenceEquals(regions.Browser, created.Value);

    /// <summary>
    /// Shows the report of the last metadata import in the place of the item view.
    /// </summary>
    public void ShowImportReport()
    {
        if (importReport is null || !LeaveRunComparison(ShowImportReport))
        {
            return;
        }

        LeaveTags();
        var page = importReport.Value;
        if (!IsImportReportShown)
        {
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
                replaced = regions.Browser;
            }

            regions.Browser = page;
        }

        _ = page.ActivateAsync();
    }

    /// <summary>
    /// Shows the Review page in place of the media browser, and loads it (E08-S01-T04).
    /// </summary>
    public void ShowReview()
    {
        if (singleReview is not null && !singleReviewWired)
        {
            singleReviewWired = true;
            review.StartRequested += (_, request) => ShowSingleReview(request);
        }

        if (!LeaveRunComparison(ShowReview))
        {
            return;
        }

        LeaveImportReport();
        LeaveTags();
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

        LeaveImportReport();
        LeaveTags();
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
    /// Shows the Tags page, then runs what needs it there. Leaving a comparison may ask first; Stay runs nothing.
    /// </summary>
    /// <param name="shown">What runs once the page is shown.</param>
    public void ShowTags(Action shown)
    {
        ArgumentNullException.ThrowIfNull(shown);
        if (tags is null || !LeaveRunComparison(() => ShowTags(shown)))
        {
            return;
        }

        ShowTags();
        shown();
    }

    /// <summary>
    /// Shows the Tags page in place of the media browser, and loads it.
    /// </summary>
    public void ShowTags()
    {
        if (tags is null || !LeaveRunComparison(ShowTags))
        {
            return;
        }

        LeaveImportReport();
        var page = tags.Value;
        if (!IsTagsShown)
        {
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
                replaced = regions.Browser;
            }

            regions.Browser = page;
        }

        _ = page.ActivateAsync();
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
        else if (IsImportReportShown)
        {
            importReport!.Value.Deactivate();
        }
        else if (IsTagsShown)
        {
            tags!.Value.Deactivate();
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
        if (runComparison is null)
        {
            return;
        }

        // Open already, e.g. from a finished job's toast: read the queue again for the new items.
        if (regions.Browser is RunComparisonViewModel { IsQueue: true } open)
        {
            _ = open.RefreshQueueAsync();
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

    /// <summary>
    /// Closes the comparison or the queue when a library change takes its place, without asking: the library it
    /// belongs to has been left already (its choices were asked about then). A running bulk action stops.
    /// </summary>
    public void CloseForLibraryChange()
    {
        if (IsSingleReviewShown)
        {
            CloseSingleReview();
        }

        CloseRunComparison();
        ShowBrowser();
    }

    /// <summary>
    /// Leaves the comparison before something else takes its place. A comparison with choices not applied asks Save /
    /// Discard / Stay first (D407), and a running bulk action asks whether to stop it; what replaces it comes once the
    /// user chose to go on. Stay keeps the comparison.
    /// </summary>
    /// <param name="then">What runs once the comparison is left after asking.</param>
    /// <returns><see langword="true"/> if nothing had to be asked, so the caller can go on now.</returns>
    public bool LeaveRunComparison(Action then)
    {
        ArgumentNullException.ThrowIfNull(then);
        if (IsSingleReviewShown)
        {
            _ = LeaveSingleReviewAsync(then);
            return false;
        }

        if (regions.Browser is not RunComparisonViewModel page || !(page.HasPendingChoices || page.IsBulkRunning))
        {
            CloseRunComparison();
            return true;
        }

        _ = LeaveAsync(page, then);
        return false;
    }

    // Another page takes the report's place: what the report replaced stays remembered.
    private void LeaveImportReport()
    {
        if (IsImportReportShown)
        {
            importReport!.Value.Deactivate();
            regions.Browser = replaced;
            replaced = null;
        }
    }

    // Another page takes the Tags page's place: what it replaced stays remembered.
    private void LeaveTags()
    {
        if (IsTagsShown)
        {
            tags!.Value.Deactivate();
            regions.Browser = replaced;
            replaced = null;
        }
    }

    // Single review fills the window; a command that opens another page leaves it first, asking about staged edits.
    private async Task LeaveSingleReviewAsync(Action then)
    {
        if (singleReview is not null && await singleReview.Value.ConfirmLeaveItemAsync() && IsSingleReviewShown)
        {
            CloseSingleReview();
            then();
        }
    }

    private void ShowSingleReview(ReviewStartRequest request)
    {
        if (singleReview is null || IsSingleReviewShown)
        {
            return;
        }

        beforeSingleReview = regions.Browser;
        regions.Browser = singleReview.Value;
        regions.IsFullWindow = true;
        _ = singleReview.Value.OpenAsync(request.Scope, request.Order, CloseSingleReview, request.After);
    }

    // Esc, Grid or ✕: the Review page comes back at the same place, with its figures read again.
    private void CloseSingleReview()
    {
        if (singleReview is null || !IsSingleReviewShown)
        {
            return;
        }

        var shown = singleReview.Value.CurrentPosition;
        singleReview.Value.Deactivate();
        regions.IsFullWindow = false;
        regions.Browser = beforeSingleReview ?? review;
        beforeSingleReview = null;
        if (IsReviewShown)
        {
            _ = review.ActivateAsync(shown, fromSingle: true);
        }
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

        // The comparison may have changed what the Review page lists.
        if (IsReviewShown)
        {
            _ = review.ActivateAsync(shown: null, fromSingle: true);
        }

        RunComparisonClosed?.Invoke(this, EventArgs.Empty);
    }
}
