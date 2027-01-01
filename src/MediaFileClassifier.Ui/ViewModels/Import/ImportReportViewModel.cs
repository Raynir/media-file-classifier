using System.Collections.ObjectModel;
using System.Data.Common;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.ViewModels.Import;

/// <summary>The tabs of the Report page, in their order.</summary>
public enum ImportReportTab
{
    /// <summary>Matched items.</summary>
    Matched,

    /// <summary>Matches to confirm.</summary>
    Review,

    /// <summary>Items with no file.</summary>
    Unmatched,

    /// <summary>Fields that differ.</summary>
    Conflicts,
}

/// <summary>
/// The Report page of the last metadata import (E07-S09 sections 5 to 7), in the place of the item view.
/// </summary>
public sealed partial class ImportReportViewModel : ViewModelBase, IBrowserPage
{
    private readonly ImportReportContext context;
    private IPackageImportReportStore? shownStore;
    private bool showsReadFailure;
    private IPackageImportReportStore? watched;
    private Guid? shownImport;
    private bool busyHere;
    private CancellationTokenSource? merging;

    /// <summary>Initializes a new instance of the <see cref="ImportReportViewModel"/> class.</summary>
    /// <param name="context">What the page needs from the app.</param>
    public ImportReportViewModel(ImportReportContext context)
    {
        this.context = context;
        Matched = new MatchedTabViewModel(context);
        Review = new ReviewTabViewModel(context, this);
        Unmatched = new UnmatchedTabViewModel(context, this);
        Conflicts = new ConflictsTabViewModel(context, this);
        foreach (var tab in Tabs())
        {
            tab.ReadFailed = ShowReadFailure;
            tab.ReadDone = ForgetReadFailure;
        }
    }

    /// <summary>Gets or sets what Undo import does; while <see langword="null"/> the button is hidden.</summary>
    public Action? Undo { get; set; }

    /// <summary>Gets or sets what Open processing queue does.</summary>
    public Action? OpenQueue { get; set; }

    /// <summary>Gets or sets what Open AI &amp; Models does.</summary>
    public Action? OpenModels { get; set; }

    /// <summary>Gets whether Undo import shows.</summary>
    public bool CanUndo => Undo is not null;

    /// <summary>Gets whether the import can still be undone: its backup is there and not yet expired (D931).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UndoUnavailableReason))]
    public partial bool IsUndoAvailable { get; private set; }

    /// <summary>Gets why Undo import is disabled, or <see langword="null"/> while it isn't.</summary>
    public string? UndoUnavailableReason => IsUndoAvailable ? null : context.Localizer["Undo_Expired"];

    /// <summary>Gets the Matched tab.</summary>
    public MatchedTabViewModel Matched { get; }

    /// <summary>Gets the Needs review tab.</summary>
    public ReviewTabViewModel Review { get; }

    /// <summary>Gets the Unmatched tab.</summary>
    public UnmatchedTabViewModel Unmatched { get; }

    /// <summary>Gets the Conflicts tab.</summary>
    public ConflictsTabViewModel Conflicts { get; }

    /// <summary>Gets the lines of the footer's details.</summary>
    public ObservableCollection<string> Footer { get; } = [];

    /// <summary>Gets whether there is a report to show.</summary>
    [ObservableProperty]
    public partial bool HasReport { get; private set; }

    /// <summary>Gets "Metadata import · name · date".</summary>
    [ObservableProperty]
    public partial string Title { get; private set; } = string.Empty;

    /// <summary>Gets the counts in one line.</summary>
    [ObservableProperty]
    public partial string Summary { get; private set; } = string.Empty;

    /// <summary>Gets the matched share of the bar.</summary>
    [ObservableProperty]
    public partial GridLength MatchedShare { get; private set; }

    /// <summary>Gets the needs-review share of the bar.</summary>
    [ObservableProperty]
    public partial GridLength ReviewShare { get; private set; }

    /// <summary>Gets the unmatched share of the bar.</summary>
    [ObservableProperty]
    public partial GridLength UnmatchedShare { get; private set; }

    /// <summary>Gets "Matched 46,102".</summary>
    [ObservableProperty]
    public partial string MatchedHeader { get; private set; } = string.Empty;

    /// <summary>Gets "Needs review 218".</summary>
    [ObservableProperty]
    public partial string ReviewHeader { get; private set; } = string.Empty;

    /// <summary>Gets "Unmatched 1,893".</summary>
    [ObservableProperty]
    public partial string UnmatchedHeader { get; private set; } = string.Empty;

    /// <summary>Gets "Conflicts 41".</summary>
    [ObservableProperty]
    public partial string ConflictsHeader { get; private set; } = string.Empty;

    /// <summary>Gets the Matched tab's screen-reader name, "Matched, 46,102".</summary>
    [ObservableProperty]
    public partial string MatchedName { get; private set; } = string.Empty;

    /// <summary>Gets the Needs review tab's screen-reader name.</summary>
    [ObservableProperty]
    public partial string ReviewName { get; private set; } = string.Empty;

    /// <summary>Gets the Unmatched tab's screen-reader name.</summary>
    [ObservableProperty]
    public partial string UnmatchedName { get; private set; } = string.Empty;

    /// <summary>Gets the Conflicts tab's screen-reader name.</summary>
    [ObservableProperty]
    public partial string ConflictsName { get; private set; } = string.Empty;

    /// <summary>Gets or sets the selected tab's index.</summary>
    [ObservableProperty]
    public partial int SelectedTab { get; set; }

    /// <summary>Gets or sets whether the footer's details show.</summary>
    [ObservableProperty]
    public partial bool IsFooterOpen { get; set; }

    /// <summary>Gets what the last action came to, or empty.</summary>
    [ObservableProperty]
    public partial string Message { get; private set; } = string.Empty;

    /// <summary>Gets whether the message is about something that went wrong.</summary>
    [ObservableProperty]
    public partial bool IsProblem { get; private set; }

    /// <summary>Gets whether decisions are being applied.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsBusy))]
    public partial bool IsBusy { get; private set; }

    /// <summary>Gets whether confirmed matches are being merged, which has progress and can be cancelled (MFC-1202).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsBusy))]
    public partial bool IsMerging { get; private set; }

    /// <summary>Gets whether something short is running, without progress.</summary>
    public bool ShowsBusy => IsBusy && !IsMerging;

    /// <summary>Gets how many matches are merged so far.</summary>
    [ObservableProperty]
    public partial int MergeDone { get; private set; }

    /// <summary>Gets how many matches are being merged.</summary>
    [ObservableProperty]
    public partial int MergeTotal { get; private set; }

    /// <summary>Gets the progress in words.</summary>
    [ObservableProperty]
    public partial string MergeText { get; private set; } = string.Empty;

    /// <summary>Gets whether the footer offers the processing queue.</summary>
    [ObservableProperty]
    public partial bool ShowsOpenQueue { get; private set; }

    /// <summary>Gets whether the footer offers AI &amp; Models.</summary>
    [ObservableProperty]
    public partial bool ShowsOpenModels { get; private set; }

    /// <summary>
    /// Reads the report when the page is shown. Another import's report starts on the tab that needs attention.
    /// </summary>
    /// <returns>A task that completes when the page is filled.</returns>
    public async Task ActivateAsync()
    {
        Watch(context.Session.Current?.ImportReport);
        await RefreshAsync();
    }

    /// <inheritdoc />
    public bool HasNavigationEntry => false;

    /// <summary>Stops watching and drops the rows, when the page is left.</summary>
    public void Deactivate()
    {
        Watch(null);
        foreach (var tab in Tabs())
        {
            tab.Clear();
        }
    }

    /// <summary>
    /// Shows what an action came to.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="isProblem">Whether something went wrong.</param>
    public void ShowMessage(string text, bool isProblem)
    {
        showsReadFailure = false;
        Message = text;
        IsProblem = isProblem;
    }

    /// <summary>
    /// Says why a resolve didn't go through.
    /// </summary>
    /// <param name="result">The result.</param>
    /// <returns>Whether it went through.</returns>
    public bool ShowResult(PackageResolveResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var key = result.Outcome switch
        {
            PackageResolveOutcome.Done => null,
            PackageResolveOutcome.Unavailable => "Resolve_Unavailable",
            PackageResolveOutcome.ImportRunning => "Resolve_ImportRunning",
            PackageResolveOutcome.NoReport => "Resolve_NoReport",
            PackageResolveOutcome.PackageCopyMissing => "Resolve_CopyMissing",
            PackageResolveOutcome.PackageCopyChanged => "Resolve_CopyChanged",
            PackageResolveOutcome.ItemGone => "Resolve_ItemGone",
            PackageResolveOutcome.UnknownChoice => "Resolve_UnknownChoice",
            PackageResolveOutcome.DecisionNotStored => "Resolve_NotStored",
            _ => "Resolve_Unavailable",
        };
        if (key is null)
        {
            return true;
        }

        ShowMessage(context.Localizer.Get(key), isProblem: true);
        return false;
    }

    /// <summary>
    /// Says that the kept copy of the package can't be read, so matches can't be merged.
    /// </summary>
    /// <param name="outcome">What reading it came to.</param>
    public void ShowPackageProblem(PackageResolveOutcome outcome)
    {
        if (outcome is PackageResolveOutcome.PackageCopyMissing or PackageResolveOutcome.PackageCopyChanged)
        {
            ShowMessage(context.Localizer.Get(outcome == PackageResolveOutcome.PackageCopyMissing ? "Resolve_CopyMissing" : "Resolve_CopyChanged"), isProblem: true);
        }
    }

    /// <summary>
    /// Runs an action that changes the report, then reads it again. Only one runs at a time.
    /// </summary>
    /// <param name="action">The action.</param>
    /// <returns>A task that completes when the page is read again.</returns>
    public async Task RunAsync(Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (busyHere)
        {
            return;
        }

        busyHere = true;
        IsBusy = true;
        ShowMessage(string.Empty, isProblem: false);
        try
        {
            await action();
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or ObjectDisposedException)
        {
            ShowMessage(context.Localizer.Get("Resolve_Unavailable"), isProblem: true);
        }
        catch (Exception exception) when (IsDatabaseFailure(exception))
        {
            // E.g. a full disk or a locked library file: the transaction rolled back, and the user can try again.
            LogDatabaseFailure(exception);
            ShowMessage(context.Localizer.Get("Resolve_Unavailable"), isProblem: true);
        }
        finally
        {
            busyHere = false;
            IsBusy = false;
        }

        await RefreshAsync();
    }

    /// <summary>
    /// Merges confirmed matches, with progress and Cancel on the page. Call it within <see cref="RunAsync"/>.
    /// </summary>
    /// <param name="pairs">The matches.</param>
    /// <returns>What it came to.</returns>
    public async Task<PackageResolveResult> MergeAsync(IReadOnlyList<PackageMergePair> pairs)
    {
        using var stop = new CancellationTokenSource();
        merging = stop;
        ShowMergeProgress(new(0, pairs.Select(pair => pair.PackageItemId).Distinct().Count()));
        IsMerging = true;
        CancelMergeCommand.NotifyCanExecuteChanged();
        try
        {
            // A report can arrive after the merge has ended.
            var progress = new Progress<PackageResolveProgress>(value =>
            {
                if (ReferenceEquals(merging, stop))
                {
                    ShowMergeProgress(value);
                }
            });
            return await context.Sender.Send(new MergePackageMatchesCommand(pairs) { Progress = progress }, stop.Token);
        }
        finally
        {
            merging = null;
            IsMerging = false;
            CancelMergeCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanCancelMerge() => merging is { IsCancellationRequested: false };

    [RelayCommand(CanExecute = nameof(CanCancelMerge))]
    private void CancelMerge()
    {
        merging?.Cancel();
        CancelMergeCommand.NotifyCanExecuteChanged();
    }

    private void ShowMergeProgress(PackageResolveProgress progress)
    {
        MergeTotal = progress.Total;
        MergeDone = progress.Done;
        MergeText = context.Localizer.Format("Report_Merging", Format.Number(progress.Done), Format.Number(progress.Total));
    }

    private IEnumerable<ReportTabViewModel> Tabs() => [Matched, Review, Unmatched, Conflicts];

    private ReportTabViewModel Current => Tabs().ElementAt(Math.Clamp(SelectedTab, 0, 3));

    private void Watch(IPackageImportReportStore? store)
    {
        if (watched is not null)
        {
            watched.Changed -= OnReportChanged;
        }

        watched = store;
        if (watched is not null)
        {
            watched.Changed += OnReportChanged;
        }
    }

    // Raised on a pool thread. An action of this page reads again itself when it is done.
    private void OnReportChanged(object? sender, EventArgs e) => UiDispatch.Post(() =>
    {
        if (!busyHere)
        {
            _ = RefreshAsync();
        }
    });

    private async Task RefreshAsync()
    {
        PackageImportOverview? overview = null;
        var store = context.Session.Current?.ImportReport;
        try
        {
            if (store is not null)
            {
                overview = await store.GetAsync();
            }
        }
        catch (ObjectDisposedException)
        {
            // The library closed.
        }
        catch (Exception exception) when (IsDatabaseFailure(exception))
        {
            // The database can't be read now: the page keeps what it showed, unless that was another library's.
            HasReport &= ReferenceEquals(store, shownStore);
            ShowReadFailure(exception);
            return;
        }

        shownStore = store;
        ForgetReadFailure();

        HasReport = overview is not null;
        if (overview is null)
        {
            return;
        }

        var other = shownImport != overview.Import.Id;
        if (other)
        {
            shownImport = overview.Import.Id;
            ShowMessage(string.Empty, isProblem: false);
            Review.Forget();
            Unmatched.Forget();
            Conflicts.Forget();
            Matched.Pager.Reset();
            IsFooterOpen = false;
        }

        Show(overview);
        if (other)
        {
            var first = overview.NeedsReviewCount > 0 ? ImportReportTab.Review
                : overview.OpenConflictCount > 0 ? ImportReportTab.Conflicts
                : ImportReportTab.Matched;
            if (SelectedTab != (int)first)
            {
                // Changing the tab loads it.
                SelectedTab = (int)first;
                return;
            }
        }

        await Current.LoadAsync();
    }

    private void Show(PackageImportOverview overview)
    {
        var localizer = context.Localizer;
        var import = overview.Import;
        IsUndoAvailable = import.BackupFileName is not null && (context.Clock ?? TimeProvider.System).GetUtcNow() < import.UndoExpiresAt;
        var total = overview.MatchedCount + overview.NeedsReviewCount + overview.UnmatchedCount;
        Title = localizer.Format("Report_Title", import.PackageName, Format.DateTime(import.FinishedAt));
        Summary = localizer.Format(
            "Report_Summary",
            localizer.Counted("Report_Summary_Matched", total, Format.Number(overview.MatchedCount), Format.Number(total)),
            localizer.Counted("Report_Summary_Review", overview.NeedsReviewCount),
            Format.Number(overview.UnmatchedCount),
            localizer.Counted("Report_Summary_Conflicts", overview.OpenConflictCount));
        MatchedShare = new(overview.MatchedCount, GridUnitType.Star);
        ReviewShare = new(overview.NeedsReviewCount, GridUnitType.Star);
        UnmatchedShare = new(overview.UnmatchedCount, GridUnitType.Star);
        MatchedHeader = Header("Report_Tab_Matched", overview.MatchedCount);
        ReviewHeader = Header("Report_Tab_Review", overview.NeedsReviewCount);
        UnmatchedHeader = Header("Report_Tab_Unmatched", overview.UnmatchedCount);
        ConflictsHeader = Header("Report_Tab_Conflicts", overview.OpenConflictCount);
        MatchedName = Name("Report_Tab_Matched", overview.MatchedCount);
        ReviewName = Name("Report_Tab_Review", overview.NeedsReviewCount);
        UnmatchedName = Name("Report_Tab_Unmatched", overview.UnmatchedCount);
        ConflictsName = Name("Report_Tab_Conflicts", overview.OpenConflictCount);
        Matched.Show(overview);
        ShowFooter(overview);

        string Header(string key, int count) => $"{localizer.Get(key)} {Format.Number(count)}";
        string Name(string key, int count) => $"{localizer.Get(key)}, {Format.Number(count)}";
    }

    private void ShowFooter(PackageImportOverview overview)
    {
        var localizer = context.Localizer;
        var summary = overview.Import.Summary;
        var data = summary.LibraryData;
        Footer.Clear();
        var collections = data.CollectionsAdded + data.CollectionsMatched;
        var searches = data.SavedSearchesAdded + data.SavedSearchesRenamed;
        if (collections + searches > 0)
        {
            Footer.Add(localizer.Format(
                "Report_Footer_Merged",
                localizer.Counted("Report_Footer_Collections", collections),
                localizer.Counted("Report_Footer_Searches", searches)));
        }

        Add(data.SavedSearchesKept, "Report_Footer_Kept");
        Add(data.SavedSearchesWithDroppedFilters, "Report_Footer_DroppedFilter");
        Add(summary.SkippedRows, "Report_Footer_Skipped");
        Add(overview.ReturnedToReview, "Report_Footer_Unreviewed");

        var queued = summary.QueuedToEmbed;
        ShowsOpenQueue = false;
        ShowsOpenModels = false;
        if (summary.EmbeddedCount > 0)
        {
            Footer.Add(localizer.Counted("Embed_Imported", summary.EmbeddedCount));
            var others = summary.ImportedModels.Where(model => summary.SearchModel is { } active && model != active).ToList();
            if (others.Count > 0)
            {
                Footer.Add(localizer.Format("Embed_OtherModel", string.Join(", ", others), summary.SearchModel!));
            }
        }

        if (summary.SearchModel is null && (queued > 0 || summary.UnavailableModels.Count > 0 || summary.PackageEmbeddingCount == 0))
        {
            Footer.Add(localizer.Get("Embed_NoModel"));
            ShowsOpenModels = OpenModels is not null;
        }
        else if (summary.SearchModel is { } model && summary.UnavailableModels.Count > 0)
        {
            Footer.Add(localizer.Counted("Embed_Queued", queued, string.Join(", ", summary.UnavailableModels), Format.Number(queued), model));
            ShowsOpenQueue = OpenQueue is not null;
        }
        else if (summary.PackageEmbeddingCount == 0 && queued > 0)
        {
            Footer.Add(localizer.Counted("Embed_NoneInPackage", queued));
            ShowsOpenQueue = OpenQueue is not null;
        }

        void Add(int count, string key)
        {
            if (count > 0)
            {
                // The dropped-filter line reads the same for any count, so it has no singular text.
                Footer.Add(key == "Report_Footer_DroppedFilter" ? localizer.Format(key, Format.Number(count)) : localizer.Counted(key, count));
            }
        }
    }

    partial void OnSelectedTabChanged(int value)
    {
        foreach (var tab in Tabs().Where(tab => tab != Current))
        {
            tab.Clear();
        }

        _ = Current.LoadAsync();
    }

    [RelayCommand]
    private void Back() => context.Library.Close();

    [RelayCommand]
    private void UndoImport() => Undo?.Invoke();

    [RelayCommand]
    private void OpenProcessingQueue() => OpenQueue?.Invoke();

    [RelayCommand]
    private void OpenAiModels() => OpenModels?.Invoke();

    // The writes go through EF, which wraps the database's own error.
    internal static bool IsDatabaseFailure(Exception exception) => exception is DbException || exception.InnerException is DbException;

    [LoggerMessage(Level = LogLevel.Warning, Message = "The library database refused to read or change the import report")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    private void ShowReadFailure(Exception exception)
    {
        LogDatabaseFailure(exception);
        ShowMessage(context.Localizer.Get("Resolve_Unavailable"), isProblem: true);
        showsReadFailure = true;
    }

    // Only a failed read's message goes away by itself: what an action came to stays until the next one.
    private void ForgetReadFailure()
    {
        if (showsReadFailure)
        {
            ShowMessage(string.Empty, isProblem: false);
        }
    }

    private void LogDatabaseFailure(Exception exception)
    {
        if (context.Log is { } log)
        {
            LogFailed(log, exception);
        }
    }
}
