using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Testing.Activity;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Activity;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Activity;
using MediaFileClassifier.UseCases.Activity;
using MediaFileClassifier.UseCases.Activity.GetActivityPage;
using MediatR;

namespace MediaFileClassifier.Ui.Tests.Activity;

/// <summary>
/// The activity log window's view model (E15-S04-T02), against an in-memory log.
/// </summary>
public sealed class ActivityLogViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 22, 15, 0, 0, TimeSpan.Zero);

    private readonly InMemoryActivityRepository log = new();
    private readonly ActivityChanges changes = new();
    private readonly HashSet<Id<IndexedFolder>> existing = [];
    private readonly RecordingNavigator navigator = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Refresh_GroupsEventsByDay_WithTodayAndYesterdayHeaders()
    {
        Add(ActivityEventType.Import, Now.AddHours(-1));
        Add(ActivityEventType.Rescan, Now.AddHours(-2));
        Add(ActivityEventType.Analysis, Now.AddDays(-1));
        Add(ActivityEventType.Export, Now.AddDays(-5));
        var model = CreateModel();

        await model.RefreshAsync(Token);

        Assert.Equal(
            ["Today", "Import finished", "Rescan finished", "Yesterday", "Analysis finished", Now.AddDays(-5).ToString("D", System.Globalization.CultureInfo.CurrentCulture), "Export finished"],
            model.Rows.Select(row => row.IsHeader ? row.Header : row.Title));
    }

    [Fact]
    public async Task Refresh_ShowsTwoLines_WithSubjectAndNamedCounts()
    {
        Add(ActivityEventType.Rescan, Now, subject: @"C:\Photos", counts: new() { [ActivityCounts.Added] = 3, [ActivityCounts.Missing] = 1, [ActivityCounts.Failed] = 0 });
        var model = CreateModel();

        await model.RefreshAsync(Token);

        var row = Assert.Single(model.Rows, candidate => candidate.IsEvent);
        Assert.Equal((@"New: 3 · Missing: 1 · C:\Photos", Now.ToString("t", System.Globalization.CultureInfo.CurrentCulture)), (row.Detail, row.Time));
    }

    [Fact]
    public async Task Refresh_ToleratesUnknownAndMissingCounts()
    {
        Add(ActivityEventType.Import, Now, counts: new() { ["future-count"] = 9 });
        Add(ActivityEventType.Rescan, Now.AddMinutes(-1));
        var model = CreateModel();

        await model.RefreshAsync(Token);

        Assert.Equal(["", "No changes"], model.Rows.Where(row => row.IsEvent).Select(row => row.Detail));
    }

    [Fact]
    public async Task Refresh_WithoutEvents_ShowsTheEmptyState()
    {
        var model = CreateModel();

        await model.RefreshAsync(Token);

        Assert.Equal((true, false, false), (model.IsEmpty, model.IsFilteredEmpty, model.HasMore));
    }

    [Fact]
    public async Task SelectChip_ListsOnlyItsEvents_AndErrorsHideInfo()
    {
        Add(ActivityEventType.Import, Now);
        Add(ActivityEventType.Rescan, Now.AddMinutes(-1), ActivitySeverity.Warning);
        var model = CreateModel();
        await model.RefreshAsync(Token);

        await model.SelectChipAsync(model.Chips.Single(chip => chip.Key == "Errors"));

        Assert.Equal(["Rescan finished"], model.Rows.Where(row => row.IsEvent).Select(row => row.Title));
        Assert.True(model.Chips.Single(chip => chip.Key == "Errors").IsSelected);
        Assert.False(model.Chips[0].IsSelected);
    }

    [Fact]
    public async Task ReviewChip_ListsReviewActions_AndTheirUndo()
    {
        Add(ActivityEventType.Review, Now, counts: new() { [ActivityCounts.Accepted] = 12 });
        Add(ActivityEventType.Review, Now.AddMinutes(-1), counts: new() { [ActivityCounts.Restored] = 3 });
        Add(ActivityEventType.Review, Now.AddMinutes(-2), counts: new() { [ActivityCounts.Reanalyzed] = 40 });
        Add(ActivityEventType.Import, Now.AddMinutes(-3));
        var model = CreateModel();
        await model.RefreshAsync(Token);

        await model.SelectChipAsync(model.Chips.Single(chip => chip.Key == "Review"));

        Assert.Equal(
            [("Review action", "Accepted: 12"), ("Review action undone", "Restored: 3"), ("Review action", "Re-analysis queued: 40")],
            model.Rows.Where(row => row.IsEvent).Select(row => (row.Title, row.Detail)));
    }

    [Fact]
    public async Task SelectChip_WithNoMatch_ShowsTheFilteredEmptyState()
    {
        Add(ActivityEventType.Import, Now);
        var model = CreateModel();
        await model.RefreshAsync(Token);

        await model.SelectChipAsync(model.Chips.Single(chip => chip.Key == "Exports"));

        Assert.Equal((false, true, 0), (model.IsEmpty, model.IsFilteredEmpty, model.Rows.Count));
    }

    [Fact]
    public async Task SelectChip_OnTheChipInForce_KeepsItSelected()
    {
        var model = CreateModel();
        await model.RefreshAsync(Token);

        await model.SelectChipAsync(model.Chips[0]);

        Assert.True(model.Chips[0].IsSelected);
    }

    [Fact]
    public async Task Attach_ResetsTheFilterToAll()
    {
        Add(ActivityEventType.Import, Now);
        var model = CreateModel();
        await model.RefreshAsync(Token);
        await model.SelectChipAsync(model.Chips.Single(chip => chip.Key == "Exports"));

        model.Attach();
        await model.RefreshAsync(Token);

        Assert.Equal((true, 2), (model.Chips[0].IsSelected, model.Rows.Count));
    }

    [Fact]
    public async Task LoadMore_AddsTheNextPage_UntilTheEnd()
    {
        for (var i = 0; i < ActivityLogViewModel.PageSize + 20; i++)
        {
            Add(ActivityEventType.Import, Now.AddSeconds(-i));
        }

        var model = CreateModel();

        await model.RefreshAsync(Token);
        var first = (model.Rows.Count(row => row.IsEvent), model.HasMore);
        await model.LoadMoreAsync(Token);

        Assert.Equal(((ActivityLogViewModel.PageSize, true), (ActivityLogViewModel.PageSize + 20, false)), (first, (model.Rows.Count(row => row.IsEvent), model.HasMore)));
    }

    [Fact]
    public async Task ANewEvent_AfterAttach_IsInsertedAtTheTop_WithoutReplacingTheOtherRows()
    {
        Add(ActivityEventType.Import, Now.AddMinutes(-5));
        var posted = new List<Action>();
        var model = CreateModel(posted.Add);
        model.Attach();
        await model.RefreshAsync(Token);
        var before = model.Rows.ToList();

        Add(ActivityEventType.Rescan, Now);
        changes.Raise();
        Assert.Single(posted);
        posted[0]();
        await TestWait.UntilAsync(() => model.Rows.Count == before.Count + 1, () => "model.Rows.Count == before.Count + 1");

        Assert.Equal(("Rescan finished", true), (model.Rows[1].Title, before.All(model.Rows.Contains)));
    }

    [Fact]
    public void Detach_StopsFollowingNewEvents()
    {
        var posted = new List<Action>();
        var model = CreateModel(posted.Add);
        model.Attach();
        model.Detach();

        changes.Raise();

        Assert.Empty(posted);
    }

    [Theory]
    [InlineData(MetadataOperationKind.TagRename, "puppy → dog", 1, "Tag puppy renamed to dog")]
    [InlineData(MetadataOperationKind.TagMerge, "puppy → dog", 1, "Tag puppy merged into dog")]
    [InlineData(MetadataOperationKind.TagMerge, "puppy, doggy → dog", 2, "Tags puppy, doggy merged into dog")]
    [InlineData(MetadataOperationKind.TagDelete, "blur", 1, "Tag blur deleted")]
    [InlineData(MetadataOperationKind.TagDelete, "blur, dark", 2, "Tags blur, dark deleted")]
    public void TagChange_IsOneSentence_AndAnUndoneOneKeepsItOnTheSecondLine(MetadataOperationKind kind, string subject, int tags, string sentence)
    {
        var presentation = new ActivityPresentation(TestLocalizer.EnUs());
        ActivityEvent Event(string count) => new(
            Id<ActivityEvent>.New(), ActivityEventType.TagChange, ActivitySeverity.Info, Now, subject,
            new Dictionary<string, long> { [count] = 418, [ActivityCounts.TagKind] = (long)kind, [ActivityCounts.TagSources] = tags }, null, null);

        var done = Event(ActivityCounts.Items);
        Assert.Equal(sentence, presentation.Title(done));
        Assert.Equal("Items: 418", presentation.Detail(done));

        var undone = Event(ActivityCounts.Restored);
        Assert.Equal("Tag change undone", presentation.Title(undone));
        Assert.EndsWith(sentence, presentation.Detail(undone), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ActivitySeverity.Info, ActivityCounts.Items, "Tags changed")]
    [InlineData(ActivitySeverity.Error, ActivityCounts.Items, "Tag change failed")]
    [InlineData(ActivitySeverity.Info, ActivityCounts.Restored, "Tag change undone")]
    public void TagChange_HasATitlePerOutcome(ActivitySeverity severity, string count, string title)
    {
        var row = new ActivityEvent(
            Id<ActivityEvent>.New(), ActivityEventType.TagChange, severity, Now, "puppy → dog", new Dictionary<string, long> { [count] = 0 }, null, null);

        Assert.Equal(title, new ActivityPresentation(Localizer.Current).Title(row));
    }

    [Fact]
    public async Task ShowItems_IsOnlyOnRowsWhoseFolderStillExists_AndOpensTheFolder()
    {
        var folder = Id<IndexedFolder>.New();
        existing.Add(folder);
        var gone = Id<IndexedFolder>.New();
        Add(ActivityEventType.Import, Now, folder: folder);
        Add(ActivityEventType.Import, Now.AddMinutes(-1), folder: gone);
        Add(ActivityEventType.BulkEdit, Now.AddMinutes(-2));
        var model = CreateModel();

        await model.RefreshAsync(Token);
        var rows = model.Rows.Where(row => row.IsEvent).ToList();
        rows[0].ShowItemsCommand!.Execute(null);

        Assert.Equal([true, false, false], rows.Select(row => row.CanShowItems));
        Assert.Equal([folder], navigator.Shown);
    }

    [Fact]
    public async Task LoadMore_DuringARefresh_NeitherDropsTheRefresh_NorRepeatsARow()
    {
        for (var i = 0; i < ActivityLogViewModel.PageSize + 20; i++)
        {
            Add(ActivityEventType.Import, Now.AddSeconds(-i - 10));
        }

        var sender = new LogSender(log, existing);
        var model = new ActivityLogViewModel(sender, changes, TestLocalizer.EnUs(), new ManualClock(Now, TimeZoneInfo.Utc), navigator, null, action => action());
        await model.RefreshAsync(Token);
        var gate = new TaskCompletionSource();
        sender.Gate = gate;
        Add(ActivityEventType.Rescan, Now);

        var refresh = model.RefreshAsync(Token);
        var more = model.LoadMoreAsync(Token);
        gate.SetResult();
        await Task.WhenAll(refresh, more);

        var events = model.Rows.Where(row => row.IsEvent).ToList();
        Assert.Equal((ActivityLogViewModel.PageSize + 21, "Rescan finished", false), (events.Count, events[0].Title, model.HasMore));
        Assert.Equal(events.Count, events.Select(row => row.Key).Distinct().Count());
    }

    [Fact]
    public async Task ABigList_SyncsRowsToTheLog_WhenTheFrontIsTrimmedAndNewEventsArrive()
    {
        const int Count = 5000;
        for (var i = 0; i < Count; i++)
        {
            Add(ActivityEventType.Import, Now.AddSeconds(-i - 10));
        }

        var model = CreateModel();
        await model.RefreshAsync(Token);
        while (model.HasMore)
        {
            await model.LoadMoreAsync(Token);
        }

        Assert.Equal(Count, model.Rows.Count(row => row.IsEvent));

        // The newest 1,000 are gone and two new ones came in: every row at the front changes.
        log.Events.RemoveAll(activity => activity.OccurredAt > Now.AddSeconds(-1010));
        Add(ActivityEventType.Rescan, Now);
        Add(ActivityEventType.Rescan, Now.AddSeconds(-1));
        await model.RefreshAsync(Token);

        var keys = model.Rows.Where(row => row.IsEvent).Select(row => row.Key).ToList();
        var expected = log.Events.OrderByDescending(activity => activity.OccurredAt).Take(keys.Count).Select(activity => $"event:{activity.Id}").ToList();
        Assert.Equal(expected, keys);
        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [Fact]
    public async Task ARepositoryFailure_IsLogged_AndKeepsTheRowsShown()
    {
        Add(ActivityEventType.Import, Now);
        for (var i = 0; i < ActivityLogViewModel.PageSize; i++)
        {
            Add(ActivityEventType.Rescan, Now.AddSeconds(-i - 10));
        }

        var sender = new LogSender(log, existing);
        var model = new ActivityLogViewModel(sender, changes, TestLocalizer.EnUs(), new ManualClock(Now, TimeZoneInfo.Utc), navigator, null, action => action());
        await model.RefreshAsync(Token);
        var shown = model.Rows.Count;
        sender.Failure = new InvalidDataException("database is locked");

        await model.RefreshAsync(Token);
        await model.LoadMoreAsync(Token);
        Assert.Equal(shown, model.Rows.Count);
        await model.SelectChipAsync(model.Chips[1]);

        // The failures didn't escape, and the next successful load carries on.
        Assert.Equal(model.Chips[1], model.SelectedChip);
        sender.Failure = null;
        await model.RefreshAsync(Token);
        Assert.Single(model.Rows, row => row.IsEvent);
    }

    [Fact]
    public async Task ACancelledLoad_StillCancels()
    {
        Add(ActivityEventType.Import, Now);
        var sender = new LogSender(log, existing) { Failure = new OperationCanceledException() };
        var model = new ActivityLogViewModel(sender, changes, TestLocalizer.EnUs(), new ManualClock(Now, TimeZoneInfo.Utc), navigator, null, action => action());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => model.RefreshAsync(Token));
    }

    [Fact]
    public async Task ALibraryChange_EmptiesTheListAtOnce_AndListsTheNewLibrary()
    {
        Add(ActivityEventType.Import, Now);
        var session = new SwitchableSession();
        var posted = new List<Action>();
        var model = new ActivityLogViewModel(new LogSender(log, existing), changes, TestLocalizer.EnUs(), new ManualClock(Now, TimeZoneInfo.Utc), navigator, null, posted.Add, session);
        model.Attach();
        await model.RefreshAsync(Token);
        log.Events.Clear();

        session.Raise();
        Assert.Single(posted);
        posted[0]();
        await TestWait.UntilAsync(() => model.IsEmpty, () => "model.IsEmpty");

        Assert.Empty(model.Rows);
    }

    [Fact]
    public async Task SidecarRow_ShowsItsCounts()
    {
        Add(ActivityEventType.Sidecars, Now, counts: new Dictionary<string, long> { [ActivityCounts.SidecarsWritten] = 120, [ActivityCounts.SidecarsReadOnly] = 8, [ActivityCounts.SidecarsDamaged] = 3 });
        var model = CreateModel();

        await model.RefreshAsync(Token);

        var name = model.Rows.Single(row => row.IsEvent).AccessibleName;
        Assert.All(["120", "8", "3"], count => Assert.Contains(count, name, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Rows_HaveAccessibleNames_ThatReadTimeTitleAndDetail()
    {
        Add(ActivityEventType.FolderAdded, Now, subject: @"D:\Media");
        var model = CreateModel();

        await model.RefreshAsync(Token);

        Assert.Contains("Folder added. D:\\Media", model.Rows.Single(row => row.IsEvent).AccessibleName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DayHeaders_FollowTheDate_AfterMidnightWithTheWindowOpen()
    {
        // MFC-1034: 23:00 local time, one event an hour ago, and no new events after midnight.
        var evening = new DateTime(2026, 11, 22, 23, 0, 0, DateTimeKind.Unspecified);
        var clock = new ManualClock(new DateTimeOffset(evening, TimeZoneInfo.Local.GetUtcOffset(evening)).ToUniversalTime());
        Add(ActivityEventType.Import, clock.GetUtcNow().AddHours(-1));
        var model = new ActivityLogViewModel(new LogSender(log, existing), changes, TestLocalizer.EnUs(), clock, navigator, null, action => action());
        model.Attach();
        await model.RefreshAsync(Token);
        Assert.Equal("Today", model.Rows[0].Header);

        clock.Advance(TimeSpan.FromHours(2));

        await TestWait.UntilAsync(() => model.Rows[0].Header == "Yesterday", () => "model.Rows[0].Header == \"Yesterday\"");
        Assert.Equal(["Yesterday", "Import finished"], model.Rows.Select(row => row.IsHeader ? row.Header : row.Title));
        model.Detach();
    }

    [Fact]
    public async Task DayHeaders_AreNotRefreshedAfterTheWindowCloses()
    {
        var evening = new DateTime(2026, 11, 22, 23, 0, 0, DateTimeKind.Unspecified);
        var clock = new ManualClock(new DateTimeOffset(evening, TimeZoneInfo.Local.GetUtcOffset(evening)).ToUniversalTime());
        Add(ActivityEventType.Import, clock.GetUtcNow().AddHours(-1));
        var model = new ActivityLogViewModel(new LogSender(log, existing), changes, TestLocalizer.EnUs(), clock, navigator, null, action => action());
        model.Attach();
        await model.RefreshAsync(Token);
        model.Detach();

        clock.Advance(TimeSpan.FromHours(2));

        Assert.Equal("Today", model.Rows[0].Header);
    }

    private ActivityLogViewModel CreateModel(Action<Action>? post = null) =>
        new(new LogSender(log, existing), changes, TestLocalizer.EnUs(), new ManualClock(Now, TimeZoneInfo.Utc), navigator, null, post ?? (action => action()));

    private void Add(
        ActivityEventType type,
        DateTimeOffset at,
        ActivitySeverity severity = ActivitySeverity.Info,
        string? subject = null,
        Dictionary<string, long>? counts = null,
        Id<IndexedFolder>? folder = null) =>
        log.Events.Add(new ActivityEvent(Id<ActivityEvent>.New(), type, severity, at, subject, counts, folder, null));

    private sealed class RecordingNavigator : IActivityNavigator
    {
        public List<Id<IndexedFolder>> Shown { get; } = [];

        public void ShowFolder(Id<IndexedFolder> folderId) => Shown.Add(folderId);

        public void ShowImportReport() => Assert.Fail("No import rows here.");

        public void UndoImport() => Assert.Fail("No import rows here.");
    }

    private sealed class SwitchableSession : ILibrarySession
    {
        public event EventHandler? CurrentChanged;

        public IOpenLibrary? Current => null;

        public Task SetCurrentAsync(IOpenLibrary? library) => Task.CompletedTask;

        public void Raise() => CurrentChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class LogSender(InMemoryActivityRepository log, HashSet<Id<IndexedFolder>> existing) : FakeSender
    {
        public TaskCompletionSource? Gate { get; set; }

        public Exception? Failure { get; set; }

        public override async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (Gate is { } gate)
            {
                await gate.Task;
            }

            return await base.Send(request, cancellationToken);
        }

        protected override object? Handle(object request)
        {
            if (Failure is { } failure)
            {
                throw failure;
            }

            var query = (GetActivityPageQuery)request;
            var page = log.GetPageAsync(query.Filter, query.Skip, query.Take).Result;
            var total = log.CountAsync(query.Filter).Result;
            return new ActivityPage([.. page.Select(activity => new ActivityEntry(activity, activity.FolderId is { } id && existing.Contains(id) ? id : null))], total);
        }
    }
}
