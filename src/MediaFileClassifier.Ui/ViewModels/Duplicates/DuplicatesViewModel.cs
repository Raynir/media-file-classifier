using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Duplicates;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Duplicates;
using MediaFileClassifier.UseCases.Duplicates.DetectDuplicates;
using MediaFileClassifier.UseCases.Duplicates.Resolution.BulkResolution;
using MediaFileClassifier.UseCases.Duplicates.Resolution.IgnoreDuplicateGroup;
using MediaFileClassifier.UseCases.Duplicates.Resolution.ResolutionPreview;
using MediaFileClassifier.UseCases.Duplicates.Resolution.ResolveDuplicateGroup;
using MediaFileClassifier.UseCases.Duplicates.Review;
using MediaFileClassifier.UseCases.Pairs.HasPairedFiles;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Duplicates;

/// <summary>
/// The Duplicates view (E12-S03): the open groups in a list on the left, sortable and filtered by type, and the
/// comparison of the selected group on the right. It fills the main content area in place of the media browser.
/// </summary>
public sealed partial class DuplicatesViewModel : ViewModelBase, IBrowserPage
{
    private readonly ISender sender;
    private readonly ILibrarySession session;
    private readonly Localizer localizer;
    private readonly IDuplicateResolutionDialogs dialogs;
    private readonly ILogger logger;
    private readonly Action<Action> post;
    private IDuplicateGroupRepository? watched;
    private int generation;
    private bool constructed;
    private bool reloading;
    private int endedRuns;
    private string? runningText;

    /// <summary>
    /// Initializes a new instance of the <see cref="DuplicatesViewModel"/> class.
    /// </summary>
    /// <param name="sender">Sends the queries and commands.</param>
    /// <param name="session">Holds the open library.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="comparison">The comparison of the selected group.</param>
    /// <param name="dialogs">Shows the resolve dialog.</param>
    /// <param name="logger">Logs a resolution or undo that failed.</param>
    /// <param name="jobs">Tells when a "Find duplicates" run ended; without it, its text stays.</param>
    /// <param name="post">Runs an action on the UI thread, or <see langword="null"/> for the Avalonia dispatcher.</param>
    public DuplicatesViewModel(
        ISender sender,
        ILibrarySession session,
        Localizer localizer,
        DuplicateComparisonViewModel comparison,
        IDuplicateResolutionDialogs dialogs,
        ILogger<DuplicatesViewModel>? logger = null,
        IJobProgress? jobs = null,
        Action<Action>? post = null)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(comparison);

        Comparison = comparison;
        this.sender = sender;
        this.session = session;
        this.localizer = localizer;
        this.dialogs = dialogs;
        this.logger = logger ?? (ILogger)NullLogger.Instance;
        History = new DuplicateHistoryViewModel(sender, localizer, this.logger);
        SortOptions =
        [
            new(DuplicateGroupSort.WastedSpace, localizer.Get("Duplicates_Sort_Wasted")),
            new(DuplicateGroupSort.Type, localizer.Get("Duplicates_Sort_Type")),
            new(DuplicateGroupSort.GroupSize, localizer.Get("Duplicates_Sort_Size")),
        ];
        SelectedSort = SortOptions[0];
        TypeFilters =
        [
            new(DuplicateTypeFilter.All, localizer.Get("Duplicates_Filter_All"), SelectTypeAsync) { IsSelected = true },
            new(DuplicateTypeFilter.Exact, localizer.Get("Duplicates_Filter_Exact"), SelectTypeAsync),
            new(DuplicateTypeFilter.Similar, localizer.Get("Duplicates_Filter_Similar"), SelectTypeAsync),
        ];
        Header = localizer.Get("Duplicates_Title");
        Status = string.Empty;
        this.post = post ?? (action => UiDispatch.Post(action));

        // Followed for as long as the app runs, not only while the page is shown: a run can end while the user is away.
        if (jobs is not null)
        {
            jobs.JobFinished += OnJobEnded;
            jobs.JobCancelled += OnJobEnded;
        }

        constructed = true;
    }

    /// <summary>
    /// Gets the orders to choose from.
    /// </summary>
    public IReadOnlyList<DuplicateSortOption> SortOptions { get; }

    /// <summary>
    /// Gets the type chips: All, Exact and Similar.
    /// </summary>
    public IReadOnlyList<DuplicateTypeChip> TypeFilters { get; }

    /// <summary>
    /// Gets the comparison of the selected group.
    /// </summary>
    public DuplicateComparisonViewModel Comparison { get; }

    /// <summary>
    /// Gets the History: the resolution log with undo (E12-S04-T06).
    /// </summary>
    public DuplicateHistoryViewModel History { get; }

    /// <summary>
    /// Gets a value indicating whether the History is shown instead of the open groups.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpenGroupsShown), nameof(ShowsGroupTools))]
    public partial bool IsHistoryShown { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the open groups are shown.
    /// </summary>
    public bool IsOpenGroupsShown => !IsHistoryShown;

    /// <summary>
    /// Gets a value indicating whether the type chips and the order are shown: on the open groups, when there are some.
    /// </summary>
    public bool ShowsGroupTools => !IsHistoryShown && !IsEmpty;

    /// <summary>
    /// Gets the groups shown, in the chosen order.
    /// </summary>
    public ObservableCollection<DuplicateGroupRowViewModel> Groups { get; } = [];

    /// <summary>
    /// Gets or sets the order of the list.
    /// </summary>
    [ObservableProperty]
    public partial DuplicateSortOption SelectedSort { get; set; }

    /// <summary>
    /// Gets or sets the selected group.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial DuplicateGroupRowViewModel? SelectedGroup { get; set; }

    /// <summary>
    /// Gets the header: the number of open groups and the space they waste.
    /// </summary>
    [ObservableProperty]
    public partial string Header { get; private set; }

    /// <summary>
    /// Gets the result of the last "Find duplicates" run, or an empty text.
    /// </summary>
    [ObservableProperty]
    public partial string Status { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the list is loading.
    /// </summary>
    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    /// <summary>
    /// Gets a value indicating whether there are no open groups at all.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGroups), nameof(ShowsGroupTools))]
    public partial bool IsEmpty { get; private set; }

    /// <summary>
    /// Gets a value indicating whether a group is selected.
    /// </summary>
    public bool HasSelection => SelectedGroup is not null;

    /// <summary>
    /// Gets a value indicating whether the library has open groups.
    /// </summary>
    public bool HasGroups => !IsEmpty;

    /// <summary>
    /// Loads the list and starts following the library's groups. Call it when the view is shown.
    /// </summary>
    /// <returns>A task that completes when the list is loaded.</returns>
    public Task ActivateAsync()
    {
        Watch();
        Comparison.ReloadRules();
        return RefreshAsync();
    }

    /// <summary>
    /// Stops following the library's groups. Call it when the view is replaced.
    /// </summary>
    public void Deactivate()
    {
        if (watched is not null)
        {
            watched.Changed -= OnGroupsChanged;
            watched = null;
        }

        // Nothing of the old library or view stays loaded: no group, no previews, no history.
        generation++;
        ClearGroups();
        SelectedGroup = null;
        History.Clear();
        IsHistoryShown = false;
    }

    /// <summary>
    /// Shows the open groups (the switch above the list).
    /// </summary>
    /// <returns>A task that completes when the list is loaded.</returns>
    [RelayCommand]
    public async Task ShowOpenGroupsAsync()
    {
        if (IsHistoryShown)
        {
            IsHistoryShown = false;
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Shows the History (the switch above the list) and loads its newest entries.
    /// </summary>
    /// <returns>A task that completes when the History is loaded.</returns>
    [RelayCommand]
    public async Task ShowHistoryAsync()
    {
        IsHistoryShown = true;
        await History.LoadAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Selects a type chip and shows only that type.
    /// </summary>
    /// <param name="chip">The chip.</param>
    /// <returns>A task that completes when the list is updated.</returns>
    [RelayCommand]
    public async Task SelectTypeAsync(DuplicateTypeChip? chip)
    {
        if (chip is null)
        {
            return;
        }

        foreach (var other in TypeFilters)
        {
            other.IsSelected = ReferenceEquals(other, chip);
        }

        await RefreshAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Runs the full detection pass as a background job (E12-S01-T03).
    /// </summary>
    /// <returns>A task that completes when the job is queued.</returns>
    [RelayCommand]
    public async Task FindDuplicatesAsync()
    {
        var endedBefore = Volatile.Read(ref endedRuns);
        var result = await sender.Send(new DetectDuplicatesCommand()).ConfigureAwait(true);
        var text = localizer.Get(result.Outcome switch
        {
            DetectDuplicatesOutcome.Started => "Duplicates_Find_Started",
            DetectDuplicatesOutcome.Busy => "Duplicates_Find_Busy",
            DetectDuplicatesOutcome.NothingToDo => "Duplicates_Find_NothingToDo",
            _ => "Duplicates_Find_Unavailable",
        });

        if (result.Outcome is DetectDuplicatesOutcome.Started or DetectDuplicatesOutcome.Busy)
        {
            runningText = text;

            // A short run can end before this line: then there is nothing left to say.
            if (Volatile.Read(ref endedRuns) != endedBefore)
            {
                text = string.Empty;
            }
        }

        Status = text;
    }

    /// <summary>
    /// Loads the groups again, keeping the selection when its group is still listed.
    /// </summary>
    /// <returns>A task that completes when the list is updated.</returns>
    public async Task RefreshAsync()
    {
        var mine = ++generation;
        IsLoading = Groups.Count == 0;
        var filter = TypeFilters.First(chip => chip.IsSelected).Value;
        var list = await sender.Send(new GetDuplicateGroupsQuery(SelectedSort.Value, filter)).ConfigureAwait(true);
        if (mine != generation)
        {
            return;
        }

        var selected = SelectedGroup?.Summary.Id;
        reloading = true;
        try
        {
            ClearGroups();
            foreach (var summary in list.Groups)
            {
                Groups.Add(new DuplicateGroupRowViewModel(summary, localizer, Comparison.LoadStripAsync));
            }

            SelectedGroup = Groups.FirstOrDefault(row => row.Summary.Id == selected) ?? Groups.FirstOrDefault();
        }
        finally
        {
            reloading = false;
        }

        // The comparison is kept, with the user's keeper choice, when the same group is still selected.
        if (SelectedGroup?.Summary.Id != Comparison.GroupId)
        {
            _ = Comparison.ShowAsync(SelectedGroup?.Summary.Id);
        }

        IsEmpty = list.TotalGroups == 0;
        Header = list.TotalGroups == 0
            ? localizer.Get("Duplicates_Title")
            : localizer.Plural("Duplicates_Header", list.TotalGroups, list.TotalGroups, Format.FileSize(list.TotalWastedBytes));
        IsLoading = false;
    }

    /// <summary>
    /// Marks the selected group as not duplicates (E12-S04-T01, key I): it leaves the list and isn't suggested again.
    /// </summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    public async Task IgnoreSelectedAsync()
    {
        if (SelectedGroup?.Summary.Id is not { } groupId)
        {
            return;
        }

        var ignored = await sender.Send(new IgnoreDuplicateGroupCommand(groupId)).ConfigureAwait(true);
        Status = localizer.Get(ignored is null ? "Duplicates_Ignore_Failed" : "Duplicates_Ignore_Done");
        await RefreshAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Opens the resolve dialog of the selected group with the comparison's keeper (E12-S04-T03, Enter) and does what
    /// the user chooses there.
    /// </summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    public async Task ResolveSelectedAsync()
    {
        if (SelectedGroup?.Summary.Id is not { } groupId)
        {
            return;
        }

        if (Comparison.Keeper is not { IsUnavailable: false } keeper || Comparison.GroupId != groupId)
        {
            Status = localizer.Get("Duplicates_Resolve_NoKeeper");
            return;
        }

        ResolveGroupDialogViewModel dialog;
        ResolveDuplicateGroupResult result;
        try
        {
            var preview = await sender.Send(new GetDuplicateResolutionPreviewQuery(groupId, keeper.Detail.ItemId)).ConfigureAwait(true);
            if (preview is null)
            {
                Status = localizer.Get("Duplicates_Ignore_Failed");
                await RefreshAsync().ConfigureAwait(true);
                return;
            }

            dialog = new ResolveGroupDialogViewModel(
                preview,
                localizer,
                keeperId => sender.Send(new GetDuplicateResolutionPreviewQuery(groupId, keeperId)));
            switch (await dialogs.ResolveAsync(dialog).ConfigureAwait(true))
            {
                case ResolveGroupAnswer.NotDuplicates:
                    await IgnoreSelectedAsync().ConfigureAwait(true);
                    return;
                case ResolveGroupAnswer.Resolve:
                    break;
                default:
                    return;
            }

            result = await sender.Send(new ResolveDuplicateGroupCommand(groupId, dialog.Preview.KeeperId, dialog.Options, dialog.Choices)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // E.g. the library closed while the dialog was open.
            logger.LogError(ex, "Resolving duplicate group {Group} failed", groupId);
            Status = localizer.Get("Duplicates_Resolve_Failed");
            return;
        }

        var trashed = result.Members.Count(member => member.Action == DuplicateMemberAction.Trashed);
        Status = result.Status switch
        {
            ResolveDuplicateGroupStatus.Resolved when dialog.Options.MoveToTrash => localizer.Plural("Duplicates_Resolve_DoneTrash", trashed),
            ResolveDuplicateGroupStatus.Resolved => localizer.Format("Duplicates_Resolve_Done", Format.Number(result.Members.Count - 1)),
            ResolveDuplicateGroupStatus.KeeperUnavailable => localizer.Get("Duplicates_Resolve_NoKeeper"),
            _ => localizer.Get("Duplicates_Ignore_Failed"),
        };
        await RefreshAsync().ConfigureAwait(true);

        // The report lists every file handed to the trash, and is shown only when one of them stayed (D593).
        if (result.Problems.Count > 0)
        {
            await dialogs.ShowReportAsync(new TrashReportViewModel(result.Members, localizer)).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Resolves every open exact group with its suggested keeper (E12-S04-T05): shows the plan in the bulk dialog and
    /// does what the user chooses there. Conflicting fields keep the keeper's value (D594).
    /// </summary>
    /// <returns>A task.</returns>
    [RelayCommand]
    public async Task ResolveAllExactAsync()
    {
        ResolveExactGroupsResult result;
        BulkResolveDialogViewModel dialog;
        try
        {
            IReadOnlyList<KeeperRule>? order = Comparison.Rules.Count > 0 ? [.. Comparison.Rules.Select(rule => rule.Rule)] : null;
            var plan = await sender.Send(new GetBulkResolutionPlanQuery(order)).ConfigureAwait(true);
            if (plan.Groups.Count == 0)
            {
                Status = localizer.Get("Duplicates_Bulk_None");
                return;
            }

            Id<MediaItem>[] removed = [.. plan.Groups.SelectMany(group => (group.MemberIds ?? []).Where(id => id != group.KeeperId))];
            var hasPairedRaw = await sender.Send(new HasPairedFilesQuery(removed)).ConfigureAwait(true);
            dialog = new BulkResolveDialogViewModel(plan, localizer, hasPairedRaw);
            if (!await dialogs.ResolveAllAsync(dialog).ConfigureAwait(true))
            {
                return;
            }

            result = await sender.Send(new ResolveExactGroupsCommand(plan.Groups, dialog.Options)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "Resolving all exact duplicate groups failed");
            Status = localizer.Get("Duplicates_Resolve_Failed");
            await RefreshAsync().ConfigureAwait(true);
            return;
        }

        var options = dialog.Options;
        var groups = localizer.Plural("Count_Groups", result.ResolvedGroups);
        Status = options switch
        {
            { MoveToTrash: true } => localizer.Format("Duplicates_Bulk_DoneTrash", groups, localizer.Plural("Count_Files", result.Members.Count(member => member.Action == DuplicateMemberAction.Trashed))),
            { RemoveFromLibrary: true } => localizer.Format("Duplicates_Bulk_Done", groups, localizer.Plural("Count_Files", result.Members.Count(member => member.Action == DuplicateMemberAction.Removed))),
            _ => localizer.Plural("Duplicates_Bulk_DoneKept", result.ResolvedGroups, Format.Number(result.ResolvedGroups)),
        };
        if (result.SkippedGroups > 0)
        {
            Status += " " + localizer.Plural("Duplicates_Bulk_DoneSkipped", result.SkippedGroups);
        }

        await RefreshAsync().ConfigureAwait(true);

        // Like a single resolution, the report is shown only when a file stayed where it was (D593).
        if (result.Problems.Count > 0)
        {
            await dialogs.ShowReportAsync(new TrashReportViewModel(result.Members, localizer)).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Selects the next group in the list (Down).
    /// </summary>
    [RelayCommand]
    public void SelectNext() => Step(1);

    /// <summary>
    /// Selects the previous group in the list (Up).
    /// </summary>
    [RelayCommand]
    public void SelectPrevious() => Step(-1);

    // Choosing the first order in the constructor must not load: the type chips aren't there yet.
    partial void OnSelectedSortChanged(DuplicateSortOption value)
    {
        if (constructed)
        {
            _ = RefreshAsync();
        }
    }

    partial void OnSelectedGroupChanged(DuplicateGroupRowViewModel? value)
    {
        if (!reloading)
        {
            _ = Comparison.ShowAsync(value?.Summary.Id);
        }
    }

    private void ClearGroups()
    {
        foreach (var row in Groups)
        {
            row.Dispose();
        }

        Groups.Clear();
    }

    private void Step(int step)
    {
        if (Groups.Count == 0)
        {
            return;
        }

        var index = SelectedGroup is null ? 0 : Groups.IndexOf(SelectedGroup) + step;
        SelectedGroup = Groups[Math.Clamp(index, 0, Groups.Count - 1)];
    }

    private void Watch()
    {
        var duplicates = session.Current?.Duplicates;
        if (ReferenceEquals(duplicates, watched))
        {
            return;
        }

        Deactivate();
        watched = duplicates;
        if (watched is not null)
        {
            watched.Changed += OnGroupsChanged;
        }
    }

    // Reconciling raises Changed once per batch on a pool thread; the list reloads on the UI thread.
    // Raised off the UI thread. The count is read by a "Find duplicates" still waiting for its start to answer.
    private void OnJobEnded(object? sender, JobFinishedEventArgs e)
    {
        if (e.Progress.Type != DuplicateStages.DetectJob)
        {
            return;
        }

        Interlocked.Increment(ref endedRuns);
        post(ClearRunningText);
    }

    // Only the run's own text goes: a later message, such as a resolution's, stays.
    private void ClearRunningText()
    {
        if (Status == runningText)
        {
            Status = string.Empty;
        }
    }

    private void OnGroupsChanged(object? sender, EventArgs e) => UiDispatch.Post(() => _ = RefreshAsync());
}

/// <summary>
/// An order the list can be sorted in.
/// </summary>
/// <param name="Value">The order.</param>
/// <param name="Label">Its name.</param>
public sealed record DuplicateSortOption(DuplicateGroupSort Value, string Label)
{
    /// <inheritdoc />
    public override string ToString() => Label;
}

/// <summary>
/// A chip that filters the list by group type.
/// </summary>
public sealed partial class DuplicateTypeChip : ObservableObject
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DuplicateTypeChip"/> class.
    /// </summary>
    /// <param name="value">The filter.</param>
    /// <param name="label">The chip's text.</param>
    /// <param name="select">What picking the chip does.</param>
    public DuplicateTypeChip(DuplicateTypeFilter value, string label, Func<DuplicateTypeChip?, Task> select)
    {
        Value = value;
        Label = label;
        SelectCommand = new AsyncRelayCommand(() => select(this));
    }

    /// <summary>
    /// Gets the command that picks the chip.
    /// </summary>
    public IAsyncRelayCommand SelectCommand { get; }

    /// <summary>
    /// Gets the filter.
    /// </summary>
    public DuplicateTypeFilter Value { get; }

    /// <summary>
    /// Gets the chip's text.
    /// </summary>
    public string Label { get; }

    /// <summary>
    /// Gets or sets a value indicating whether the chip is selected.
    /// </summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}
