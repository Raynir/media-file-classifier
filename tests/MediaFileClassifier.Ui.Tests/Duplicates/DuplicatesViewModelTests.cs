using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.ViewModels.Duplicates;
using MediaFileClassifier.UseCases.Duplicates;
using MediaFileClassifier.UseCases.Duplicates.DetectDuplicates;
using MediaFileClassifier.UseCases.Duplicates.Resolution.IgnoreDuplicateGroup;
using MediaFileClassifier.UseCases.Duplicates.Review;

namespace MediaFileClassifier.Ui.Tests.Duplicates;

/// <summary>
/// Tests for <see cref="DuplicatesViewModel"/>: the list, its sorting and filtering, and the full detection pass (E12-S03-T01).
/// </summary>
public sealed class DuplicatesViewModelTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Refresh_ListsTheGroupsWithTheirWastedSpace_AndSummarisesThemInTheHeader()
    {
        var sender = new ListSender(Group(2, 82_000_000), Group(3, 41_000_000));
        var model = Create(sender);

        await model.RefreshAsync();

        Assert.Equal(2, model.Groups.Count);
        Assert.Equal("2 files", model.Groups[0].FilesText);
        Assert.Contains("wasted", model.Groups[0].WastedText);
        Assert.Contains("2 groups", model.Header);
        Assert.False(model.IsEmpty);
        Assert.Same(model.Groups[0], model.SelectedGroup);
    }

    [Fact]
    public async Task Refresh_ByDefault_AsksForTheMostWastedSpaceFirst()
    {
        var sender = new ListSender(Group(2, 1));
        var model = Create(sender);

        await model.RefreshAsync();

        Assert.Equal(DuplicateGroupSort.WastedSpace, sender.LastQuery!.Sort);
        Assert.Equal(DuplicateTypeFilter.All, sender.LastQuery.Filter);
    }

    [Fact]
    public async Task ChoosingASortOrder_LoadsTheListInThatOrder()
    {
        var sender = new ListSender(Group(2, 1));
        var model = Create(sender);
        await model.RefreshAsync();

        model.SelectedSort = model.SortOptions.Single(option => option.Value == DuplicateGroupSort.GroupSize);
        await sender.WaitForQueryAsync(DuplicateGroupSort.GroupSize);

        Assert.Equal(DuplicateGroupSort.GroupSize, sender.LastQuery!.Sort);
    }

    [Fact]
    public async Task SelectingATypeChip_FiltersTheListAndMarksOnlyThatChip()
    {
        var sender = new ListSender(Group(2, 1));
        var model = Create(sender);
        await model.RefreshAsync();
        var exact = model.TypeFilters.Single(chip => chip.Value == DuplicateTypeFilter.Exact);

        await model.SelectTypeCommand.ExecuteAsync(exact);

        Assert.Equal(DuplicateTypeFilter.Exact, sender.LastQuery!.Filter);
        Assert.Equal([exact], model.TypeFilters.Where(chip => chip.IsSelected));
    }

    [Fact]
    public async Task Refresh_WithoutOpenGroups_ShowsTheEmptyState()
    {
        var model = Create(new ListSender());

        await model.RefreshAsync();

        Assert.True(model.IsEmpty);
        Assert.False(model.HasGroups);
        Assert.False(model.HasSelection);
        Assert.Empty(model.Groups);
    }

    [Fact]
    public async Task Refresh_KeepsTheSelectionWhenItsGroupIsStillListed()
    {
        var first = Group(2, 5);
        var second = Group(2, 4);
        var sender = new ListSender(first, second);
        var model = Create(sender);
        await model.RefreshAsync();
        model.SelectedGroup = model.Groups[1];

        await model.RefreshAsync();

        Assert.Equal(second.Id, model.SelectedGroup!.Summary.Id);
    }

    [Theory]
    [InlineData(DetectDuplicatesOutcome.Started, "background")]
    [InlineData(DetectDuplicatesOutcome.Busy, "already running")]
    [InlineData(DetectDuplicatesOutcome.NothingToDo, "nothing to find")]
    [InlineData(DetectDuplicatesOutcome.Unavailable, "Open a library")]
    public async Task FindDuplicates_ReportsWhatTheFullPassDid(DetectDuplicatesOutcome outcome, string expected)
    {
        var sender = new ListSender { Detect = new DetectDuplicatesResult(outcome) };
        var model = Create(sender);

        await model.FindDuplicatesCommand.ExecuteAsync(null);

        Assert.Contains(expected, model.Status);
    }

    [Theory]
    [InlineData(DetectDuplicatesOutcome.Started, ProcessingJobState.Completed)]
    [InlineData(DetectDuplicatesOutcome.Started, ProcessingJobState.Failed)]
    [InlineData(DetectDuplicatesOutcome.Started, ProcessingJobState.Cancelled)]
    [InlineData(DetectDuplicatesOutcome.Busy, ProcessingJobState.Completed)]
    public async Task FindDuplicates_TheRunEnds_ItsTextGoes(DetectDuplicatesOutcome outcome, ProcessingJobState state)
    {
        var jobs = new FakeJobProgress();
        var model = Create(new ListSender { Detect = new DetectDuplicatesResult(outcome) }, jobs);
        await model.FindDuplicatesCommand.ExecuteAsync(null);
        Assert.NotEmpty(model.Status);

        End(jobs, state);

        Assert.Empty(model.Status);
    }

    [Theory]
    [InlineData(ProcessingJobState.Completed)]
    [InlineData(ProcessingJobState.Failed)]
    [InlineData(ProcessingJobState.Cancelled)]
    public async Task FindDuplicates_TheRunEndsWhileThePageIsLeft_ItsTextIsGoneOnReturn(ProcessingJobState state)
    {
        var jobs = new FakeJobProgress();
        var model = Create(new ListSender(), jobs);
        await model.ActivateAsync();
        await model.FindDuplicatesCommand.ExecuteAsync(null);
        model.Deactivate();

        End(jobs, state);
        await model.ActivateAsync();

        Assert.Empty(model.Status);
    }

    [Fact]
    public async Task FindDuplicates_TheRunEndsBeforeTheStartAnswers_NoTextIsShown()
    {
        var jobs = new FakeJobProgress();
        var sender = new ListSender(Group(2, 10)) { OnDetect = () => End(jobs, ProcessingJobState.Completed) };
        var model = Create(sender, jobs);
        await model.RefreshAsync();
        await model.IgnoreSelectedCommand.ExecuteAsync(null);

        await model.FindDuplicatesCommand.ExecuteAsync(null);

        Assert.Empty(model.Status);
    }

    [Fact]
    public async Task FindDuplicates_AnotherJobEnds_TheTextStays()
    {
        var jobs = new FakeJobProgress();
        var model = Create(new ListSender(), jobs);
        await model.FindDuplicatesCommand.ExecuteAsync(null);

        End(jobs, ProcessingJobState.Completed, "import");

        Assert.Contains("background", model.Status);
    }

    [Fact]
    public async Task FindDuplicates_ALaterMessageSurvivesTheEndOfTheRun()
    {
        var jobs = new FakeJobProgress();
        var model = Create(new ListSender(Group(2, 10)) { Ignored = true }, jobs);
        await model.RefreshAsync();
        await model.FindDuplicatesCommand.ExecuteAsync(null);
        await model.IgnoreSelectedCommand.ExecuteAsync(null);

        End(jobs, ProcessingJobState.Completed);

        Assert.Contains("Marked as not duplicates", model.Status);
    }

    [Theory]
    [InlineData(true, "Marked as not duplicates")]
    [InlineData(false, "changed or was resolved")]
    public async Task IgnoreSelected_SendsTheSelectedGroupAndReports(bool ignored, string expected)
    {
        var sender = new ListSender(Group(2, 10), Group(2, 5)) { Ignored = ignored };
        var model = Create(sender);
        await model.RefreshAsync();
        model.SelectedGroup = model.Groups[1];

        await model.IgnoreSelectedCommand.ExecuteAsync(null);

        Assert.Equal(model.Groups[1].Summary.Id, sender.LastIgnore?.GroupId);
        Assert.Contains(expected, model.Status);
    }

    [Fact]
    public async Task IgnoreSelected_NothingSelected_SendsNothing()
    {
        var sender = new ListSender();
        var model = Create(sender);
        await model.RefreshAsync();

        await model.IgnoreSelectedCommand.ExecuteAsync(null);

        Assert.Null(sender.LastIgnore);
    }

    private static DuplicatesViewModel Create(ListSender sender, FakeJobProgress? jobs = null) =>
        new(sender, new FakeBrowserSession(open: false), TestLocalizer.EnUs(), DuplicateTestBed.Comparison(sender), new NoDialogs(), jobs: jobs, post: action => action());

    private static void End(FakeJobProgress jobs, ProcessingJobState state, string type = DuplicateStages.DetectJob)
    {
        var args = new JobFinishedEventArgs(new JobProgress(Id<ProcessingJob>.New(), type, "Find duplicates", [], null), state);
        if (state == ProcessingJobState.Cancelled)
        {
            jobs.Cancel(args);
        }
        else
        {
            jobs.Finish(args);
        }
    }

    private static DuplicateGroupSummary Group(int members, long wasted) =>
        new(Id<DuplicateGroup>.New(), DuplicateGroupType.Exact, members, wasted, Start);

    private sealed class ListSender(params DuplicateGroupSummary[] groups) : FakeSender
    {
        private readonly List<DuplicateGroupSort> sorts = [];

        public GetDuplicateGroupsQuery? LastQuery { get; private set; }

        public DetectDuplicatesResult Detect { get; init; } = new(DetectDuplicatesOutcome.Started);

        public bool Ignored { get; init; } = true;

        public Action? OnDetect { get; init; }

        public IgnoreDuplicateGroupCommand? LastIgnore { get; private set; }

        public Task WaitForQueryAsync(DuplicateGroupSort sort) => TestWait.UntilAsync(() => sorts.Contains(sort), () => $"a query sorted by {sort}");

        protected override object? Handle(object request)
        {
            switch (request)
            {
                case GetDuplicateGroupsQuery query:
                    LastQuery = query;
                    sorts.Add(query.Sort);
                    return DuplicateGroupList.Create(groups, query.Sort, query.Filter);
                case DetectDuplicatesCommand:
                    OnDetect?.Invoke();
                    return Detect;
                case IgnoreDuplicateGroupCommand ignore:
                    LastIgnore = ignore;
                    return Ignored ? Id<DuplicateResolution>.New() : null;
                default:
                    return base.Handle(request);
            }
        }
    }

    private sealed class NoDialogs : MediaFileClassifier.Ui.Duplicates.IDuplicateResolutionDialogs
    {
        public Task<ResolveGroupAnswer> ResolveAsync(ResolveGroupDialogViewModel dialog) => Task.FromResult(ResolveGroupAnswer.Cancel);

        public Task<bool> ResolveAllAsync(BulkResolveDialogViewModel dialog) => Task.FromResult(false);

        public Task ShowReportAsync(TrashReportViewModel report) => Task.CompletedTask;
    }
}
