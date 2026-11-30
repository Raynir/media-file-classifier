using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.ViewModels.Duplicates;
using MediaFileClassifier.UseCases.Duplicates.Resolution.ResolutionHistory;
using MediaFileClassifier.UseCases.Duplicates.Resolution.UndoDuplicateResolution;
using MediaFileClassifier.UseCases.Duplicates.Review;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Tests.Duplicates;

/// <summary>
/// Tests for <see cref="DuplicateHistoryViewModel"/> and the Open groups / History switch (E12-S04-T06).
/// </summary>
public sealed class DuplicateHistoryViewModelTests
{
    private static readonly DateTimeOffset Created = new(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Load_ShowsEachMembersActionAndTheTrashedPaths()
    {
        var sender = new HistorySender(Resolved(trashed: true));
        var history = Create(sender);

        await history.LoadAsync();

        var entry = Assert.Single(history.Entries);
        Assert.Equal("Resolved · Exact · 3 files", entry.Title);
        Assert.Equal("Undo", entry.UndoLabel);
        Assert.True(entry.CanUndo);
        Assert.Equal(
            ["Kept", "Removed from the library and moved to the trash", "Removed from the library. Skipped: the file or its drive is read-only"],
            entry.Members.Select(member => member.Action));
        Assert.Equal(["D:\\b.jpg"], entry.TrashedPaths);
        Assert.Equal("Files moved to the trash (1)", entry.TrashedText);
        Assert.False(history.IsEmpty);
        Assert.False(history.HasMore);
    }

    [Fact]
    public async Task Load_EmptyLog_ShowsTheEmptyState()
    {
        var history = Create(new HistorySender());

        await history.LoadAsync();

        Assert.True(history.IsEmpty);
        Assert.Empty(history.Entries);
    }

    [Fact]
    public async Task ShowMore_AddsTheNextPage()
    {
        var sender = new HistorySender([.. Enumerable.Range(0, GetDuplicateResolutionHistoryQuery.PageSize + 5).Select(_ => Ignored())]);
        var history = Create(sender);
        await history.LoadAsync();
        Assert.True(history.HasMore);

        await history.ShowMoreCommand.ExecuteAsync(null);

        Assert.Equal(GetDuplicateResolutionHistoryQuery.PageSize + 5, history.Entries.Count);
        Assert.False(history.HasMore);
    }

    [Fact]
    public async Task Undo_IgnoredEntry_MarksItAsDuplicatesAgain_AndReloads()
    {
        var sender = new HistorySender(Ignored());
        var history = Create(sender);
        await history.LoadAsync();
        var entry = history.Entries[0];
        Assert.Equal("Mark as duplicates again", entry.UndoLabel);
        Assert.Equal("Not duplicates · Exact · 2 files", entry.Title);

        await history.UndoCommand.ExecuteAsync(entry);

        Assert.Equal(entry.Id, Assert.Single(sender.Undone));
        Assert.Equal("The group is suggested as duplicates again.", history.Status);
        Assert.True(history.Entries[0].IsUndone);
        Assert.False(history.Entries[0].CanUndo);
        Assert.StartsWith("Undone ", history.Entries[0].UndoneText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, "Undone: the removed files are back in the library.")]
    [InlineData(2, "Undone. 2 fields you edited after the merge were left as they are.")]
    public async Task Undo_ResolvedEntry_ReportsFieldsLeftForLaterEdits(int kept, string expected)
    {
        var sender = new HistorySender(Resolved(trashed: false))
        {
            Revert = new MetadataMergeRevertOutcome([], [], [.. Enumerable.Repeat(DescriptiveField.Title, kept)]),
        };
        var history = Create(sender);
        await history.LoadAsync();

        await history.UndoCommand.ExecuteAsync(history.Entries[0]);

        Assert.Equal(expected, history.Status);
    }

    [Fact]
    public async Task Undo_Fails_ReportsIt()
    {
        var sender = new HistorySender(Resolved(trashed: false)) { Fail = true };
        var history = Create(sender);
        await history.LoadAsync();

        await history.UndoCommand.ExecuteAsync(history.Entries[0]);

        Assert.Equal("It couldn't be undone. The log has the details.", history.Status);
    }

    [Fact]
    public async Task Switch_ShowsTheHistoryInsteadOfTheGroups_AndBack()
    {
        var sender = new HistorySender(Ignored());
        var model = new DuplicatesViewModel(sender, new FakeBrowserSession(open: false), TestLocalizer.EnUs(), DuplicateTestBed.Comparison(sender), new NoDialogs());
        await model.RefreshAsync();

        await model.ShowHistoryCommand.ExecuteAsync(null);

        Assert.True(model.IsHistoryShown);
        Assert.False(model.ShowsGroupTools);
        Assert.Single(model.History.Entries);

        await model.ShowOpenGroupsCommand.ExecuteAsync(null);

        Assert.True(model.IsOpenGroupsShown);
        model.Deactivate();
        Assert.Empty(model.History.Entries);
        Assert.False(model.IsHistoryShown);
    }

    private static DuplicateHistoryViewModel Create(HistorySender sender) => new(sender, TestLocalizer.EnUs(), NullLogger.Instance);

    private static DuplicateResolutionEntry Ignored()
    {
        var resolution = new DuplicateResolution(Id<DuplicateResolution>.New(), Id<DuplicateGroup>.New(), DuplicateGroupType.Exact, DuplicateResolutionKind.Ignored, null, false, false, false, Created, null, null);
        return new(resolution, [Member(resolution, "D:\\a.jpg", DuplicateMemberAction.Ignored), Member(resolution, "D:\\b.jpg", DuplicateMemberAction.Ignored)]);
    }

    private static DuplicateResolutionEntry Resolved(bool trashed)
    {
        var keeper = Id<MediaItem>.New();
        var resolution = new DuplicateResolution(Id<DuplicateResolution>.New(), Id<DuplicateGroup>.New(), DuplicateGroupType.Exact, DuplicateResolutionKind.Resolved, keeper, true, true, trashed, Created, null, null);
        return new(
            resolution,
            [
                new(resolution.Id, keeper, "D:\\a.jpg", DuplicateMemberAction.Kept),
                Member(resolution, "D:\\b.jpg", trashed ? DuplicateMemberAction.Trashed : DuplicateMemberAction.Removed),
                Member(resolution, "D:\\c.jpg", trashed ? DuplicateMemberAction.TrashSkipped : DuplicateMemberAction.Removed, trashed ? "ReadOnly" : null),
            ]);
    }

    private static DuplicateResolutionMember Member(DuplicateResolution resolution, string path, DuplicateMemberAction action, string? reason = null) =>
        new(resolution.Id, Id<MediaItem>.New(), path, action, reason);

    private sealed class HistorySender(params DuplicateResolutionEntry[] entries) : FakeSender
    {
        private readonly List<DuplicateResolutionEntry> log = [.. entries];

        public List<Id<DuplicateResolution>> Undone { get; } = [];

        public MetadataMergeRevertOutcome? Revert { get; init; }

        public bool Fail { get; init; }

        protected override object? Handle(object request)
        {
            switch (request)
            {
                case GetDuplicateGroupsQuery query:
                    return DuplicateGroupList.Create([], query.Sort, query.Filter);
                case GetDuplicateResolutionHistoryQuery query:
                    return new DuplicateResolutionHistory([.. log.Skip(query.Offset).Take(query.Limit)], log.Count);
                case UndoDuplicateResolutionCommand when Fail:
                    throw new InvalidOperationException("No library is open.");
                case UndoDuplicateResolutionCommand undo:
                    Undone.Add(undo.ResolutionId);
                    var index = log.FindIndex(entry => entry.Resolution.Id == undo.ResolutionId);
                    log[index].Resolution.MarkUndone(Created.AddHours(1));
                    return new UndoDuplicateResolutionResult(UndoDuplicateResolutionStatus.Undone, null, Revert);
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
