using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Duplicates;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.ViewModels.Duplicates;
using MediaFileClassifier.UseCases.Pairs.HasPairedFiles;
using MediaFileClassifier.UseCases.Duplicates.Resolution.BulkResolution;
using MediaFileClassifier.UseCases.Duplicates.Review;

namespace MediaFileClassifier.Ui.Tests.Duplicates;

/// <summary>
/// Tests for the "Resolve all exact groups" dialog and command (E12-S04-T05).
/// </summary>
public sealed class BulkResolveDialogTests
{
    private static readonly DateTimeOffset Created = new(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Dialog_SaysThatPairedRawFilesStay_OnlyWhenThereAreSome(bool hasPairedRaw)
    {
        var dialog = new BulkResolveDialogViewModel(Plan(), TestLocalizer.EnUs(), hasPairedRaw);

        Assert.Equal(hasPairedRaw, dialog.ShowsPairedRawNote);

        // Only merging removes no photo, so there is nothing to say.
        dialog.RemoveFromLibrary = false;
        Assert.False(dialog.ShowsPairedRawNote);
    }

    [Fact]
    public void Dialog_ShowsTheTotals_AndDefaultsToMergeAndRemoveWithoutTrash()
    {
        var dialog = new BulkResolveDialogViewModel(Plan(skipped: 1), TestLocalizer.EnUs());

        Assert.Equal($"2 groups · 3 files to remove · {MediaFileClassifier.Ui.Localization.Format.FileSize(3072)} wasted", dialog.SummaryText);
        Assert.Equal("1 groups have no file that can be kept and are left out.", dialog.SkippedText);
        Assert.Equal("Show all 3 file paths", dialog.PathsHeader);
        Assert.Equal(["D:\\b.jpg", "D:\\c.jpg", "D:\\e.jpg"], dialog.Paths);
        Assert.Equal(new DuplicateResolutionOptions(), dialog.Options);
        Assert.Equal("Resolve all", dialog.ResolveText);
        Assert.False(dialog.IsPathListOpen);
    }

    [Fact]
    public void Dialog_TickingTheTrash_OpensThePathListAndNamesTheFileCount_UntickingRemovalClearsIt()
    {
        var dialog = new BulkResolveDialogViewModel(Plan(), TestLocalizer.EnUs());

        dialog.MoveToTrash = true;

        Assert.True(dialog.IsPathListOpen);
        Assert.Equal("Resolve all and move 3 files to trash", dialog.ResolveText);
        Assert.True(dialog.Options.MoveToTrash);

        dialog.RemoveFromLibrary = false;

        Assert.False(dialog.CanMoveToTrash);
        Assert.False(dialog.MoveToTrash);
        Assert.Equal(new DuplicateResolutionOptions(true, false, false), dialog.Options);
    }

    [Fact]
    public async Task ResolveAll_Resolve_SendsThePlannedGroupsWithTheOptions_AndReports()
    {
        var sender = new BulkSender(Plan());
        var dialogs = new BulkDialogs(dialog =>
        {
            dialog.MoveToTrash = true;
            return true;
        });
        var model = await CreateAsync(sender, dialogs);

        await model.ResolveAllExactCommand.ExecuteAsync(null);

        var command = Assert.Single(sender.Resolved);
        Assert.Equal(2, command.Groups.Count);
        Assert.True(command.Options.MoveToTrash);
        Assert.Equal("Resolved 2 groups: 1 files moved to the trash. 1 groups changed meanwhile and were left alone.", model.Status);
        var report = Assert.Single(dialogs.Reports);
        Assert.True(report.HasProblems);
    }

    [Fact]
    public async Task ResolveAll_Cancel_ResolvesNothing()
    {
        var sender = new BulkSender(Plan());
        var model = await CreateAsync(sender, new BulkDialogs(_ => false));

        await model.ResolveAllExactCommand.ExecuteAsync(null);

        Assert.Empty(sender.Resolved);
    }

    [Fact]
    public async Task ResolveAll_NoExactGroups_OpensNoDialog()
    {
        var sender = new BulkSender(BulkResolutionPlan.Empty);
        var dialogs = new BulkDialogs(_ => true);
        var model = await CreateAsync(sender, dialogs);

        await model.ResolveAllExactCommand.ExecuteAsync(null);

        Assert.Equal(0, dialogs.Shown);
        Assert.Equal("There are no exact groups to resolve.", model.Status);
    }

    private static async Task<DuplicatesViewModel> CreateAsync(BulkSender sender, BulkDialogs dialogs)
    {
        var model = new DuplicatesViewModel(sender, new FakeBrowserSession(open: false), TestLocalizer.EnUs(), DuplicateTestBed.Comparison(sender), dialogs);
        await model.RefreshAsync();
        return model;
    }

    private static BulkResolutionPlan Plan(int skipped = 0) => new(
        [
            new BulkResolutionGroup(Id<DuplicateGroup>.New(), Id<MediaItem>.New(), ["D:\\b.jpg", "D:\\c.jpg"], 2048),
            new BulkResolutionGroup(Id<DuplicateGroup>.New(), Id<MediaItem>.New(), ["D:\\e.jpg"], 1024),
        ],
        skipped);

    private sealed class BulkDialogs(Func<BulkResolveDialogViewModel, bool> answer) : IDuplicateResolutionDialogs
    {
        public int Shown { get; private set; }

        public List<TrashReportViewModel> Reports { get; } = [];

        public Task<ResolveGroupAnswer> ResolveAsync(ResolveGroupDialogViewModel dialog) => Task.FromResult(ResolveGroupAnswer.Cancel);

        public Task<bool> ResolveAllAsync(BulkResolveDialogViewModel dialog)
        {
            Shown++;
            return Task.FromResult(answer(dialog));
        }

        public Task ShowReportAsync(TrashReportViewModel report)
        {
            Reports.Add(report);
            return Task.CompletedTask;
        }
    }

    private sealed class BulkSender(BulkResolutionPlan plan) : FakeSender
    {
        public List<ResolveExactGroupsCommand> Resolved { get; } = [];

        protected override object? Handle(object request)
        {
            switch (request)
            {
                case GetDuplicateGroupsQuery query:
                    return DuplicateGroupList.Create([new DuplicateGroupSummary(Id<DuplicateGroup>.New(), DuplicateGroupType.Exact, 2, 1000, Created)], query.Sort, query.Filter);
                case HasPairedFilesQuery:
                    return false;
                case GetBulkResolutionPlanQuery:
                    return plan;
                case ResolveExactGroupsCommand resolve:
                    Resolved.Add(resolve);
                    var id = Id<DuplicateResolution>.New();
                    return new ResolveExactGroupsResult(
                        [id, Id<DuplicateResolution>.New()],
                        1,
                        [
                            new DuplicateResolutionMember(id, Id<MediaItem>.New(), "D:\\b.jpg", DuplicateMemberAction.Trashed),
                            new DuplicateResolutionMember(id, Id<MediaItem>.New(), "N:\\c.jpg", DuplicateMemberAction.TrashSkipped, "NoTrash"),
                        ]);
                default:
                    return base.Handle(request);
            }
        }
    }
}
