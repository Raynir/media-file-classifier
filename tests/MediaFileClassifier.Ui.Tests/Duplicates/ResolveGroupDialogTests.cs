using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Duplicates;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.ViewModels.Duplicates;
using MediaFileClassifier.UseCases.Duplicates.Resolution.IgnoreDuplicateGroup;
using MediaFileClassifier.UseCases.Duplicates.Resolution.ResolutionPreview;
using MediaFileClassifier.UseCases.Duplicates.Resolution.ResolveDuplicateGroup;
using MediaFileClassifier.UseCases.Duplicates.Review;

namespace MediaFileClassifier.Ui.Tests.Duplicates;

/// <summary>
/// Tests for the resolve dialog (E12-S04-T03, D592) and how the Duplicates view opens it and acts on the answer.
/// </summary>
public sealed class ResolveGroupDialogTests
{
    private static readonly DateTimeOffset Created = new(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);
    private static readonly DescriptiveField Title = DescriptiveField.Title;

    [Fact]
    public void Dialog_SaysThatPairedRawFilesStay_OnlyWhenAFileToRemoveHasOne()
    {
        var group = new GroupFixture();
        var preview = group.Preview(group.Keeper, withConflict: false);
        ResolveGroupDialogViewModel Open(DuplicateResolutionPreview shown) =>
            new(shown, TestLocalizer.EnUs(), _ => Task.FromResult<DuplicateResolutionPreview?>(null));

        Assert.False(Open(preview).HasPairedRaw);
        Assert.False(Open(preview with { Members = [preview.Members[0] with { HasPairedRaw = true }, .. preview.Members.Skip(1)] }).HasPairedRaw);
        var paired = Open(preview with { Members = [preview.Members[0], .. preview.Members.Skip(1).Select(member => member with { HasPairedRaw = true })] });
        Assert.True(paired.ShowsPairedRawNote);
        paired.RemoveFromLibrary = false;
        Assert.False(paired.ShowsPairedRawNote);
    }

    [Fact]
    public void Dialog_Defaults_MergeAndRemoveOn_KeeperValuesPicked()
    {
        var group = new GroupFixture();
        var dialog = new ResolveGroupDialogViewModel(group.Preview(group.Keeper, withConflict: true), TestLocalizer.EnUs(), _ => Task.FromResult<DuplicateResolutionPreview?>(null));

        Assert.Equal(new DuplicateResolutionOptions(MergeMetadata: true, RemoveFromLibrary: true, MoveToTrash: false), dialog.Options);
        var conflict = Assert.Single(dialog.Conflicts);
        Assert.True(conflict.Options[0].IsKeeper);
        Assert.True(conflict.Options[0].IsSelected);
        Assert.Empty(dialog.Choices);
        Assert.Equal("1 conflicts – pick a value", dialog.ConflictsHeader);
        Assert.Contains("keeper.jpg", dialog.KeeperText, StringComparison.Ordinal);
        Assert.Equal("Others (1): copy.jpg", dialog.OthersText);
    }

    [Fact]
    public void Dialog_PickingAMemberValue_IsTheOnlyChoice()
    {
        var group = new GroupFixture();
        var dialog = new ResolveGroupDialogViewModel(group.Preview(group.Keeper, withConflict: true), TestLocalizer.EnUs(), _ => Task.FromResult<DuplicateResolutionPreview?>(null));
        var options = dialog.Conflicts[0].Options;

        options[0].IsSelected = false;
        options[1].IsSelected = true;

        Assert.Equal(FieldValue.FromText("Max"), Assert.Single(dialog.Choices, pair => pair.Key == Title).Value);
    }

    [Fact]
    public async Task Dialog_PickAnotherKeeper_LoadsItsPreview()
    {
        var group = new GroupFixture();
        var asked = new List<Id<MediaItem>>();
        var dialog = new ResolveGroupDialogViewModel(
            group.Preview(group.Keeper, withConflict: true),
            TestLocalizer.EnUs(),
            id =>
            {
                asked.Add(id);
                return Task.FromResult<DuplicateResolutionPreview?>(group.Preview(id, withConflict: false));
            });
        dialog.ToggleChangeKeeperCommand.Execute(null);

        await dialog.PickKeeperCommand.ExecuteAsync(dialog.KeeperChoices.Single(choice => !choice.IsKeeper));

        Assert.Equal([group.Copy], asked);
        Assert.Equal(group.Copy, dialog.Preview.KeeperId);
        Assert.False(dialog.HasConflicts);
        Assert.False(dialog.IsChangingKeeper);
        Assert.Contains("copy.jpg", dialog.KeeperText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolveSelected_Resolve_SendsTheKeeperOptionsAndChoices()
    {
        var group = new GroupFixture();
        var sender = new ResolveSender(group);
        var dialogs = new FakeDialogs(dialog =>
        {
            dialog.RemoveFromLibrary = false;
            dialog.Conflicts[0].Options[0].IsSelected = false;
            dialog.Conflicts[0].Options[1].IsSelected = true;
            return ResolveGroupAnswer.Resolve;
        });
        var model = await CreateAsync(sender, dialogs);

        await model.ResolveSelectedCommand.ExecuteAsync(null);

        var command = Assert.Single(sender.Resolved);
        Assert.Equal(group.GroupId, command.GroupId);
        Assert.Equal(group.Keeper, command.KeeperId);
        Assert.Equal(new DuplicateResolutionOptions(MergeMetadata: true, RemoveFromLibrary: false), command.Options);
        Assert.Equal(FieldValue.FromText("Max"), command.Choices![Title]);
        Assert.Equal("Group resolved: 1 other members handled.", model.Status);
    }

    [Theory]
    [InlineData(ResolveGroupAnswer.Cancel, 0)]
    [InlineData(ResolveGroupAnswer.NotDuplicates, 1)]
    public async Task ResolveSelected_CancelOrNotDuplicates_ResolvesNothing(ResolveGroupAnswer answer, int ignored)
    {
        var sender = new ResolveSender(new GroupFixture());
        var model = await CreateAsync(sender, new FakeDialogs(_ => answer));

        await model.ResolveSelectedCommand.ExecuteAsync(null);

        Assert.Empty(sender.Resolved);
        Assert.Equal(ignored, sender.Ignored);
    }

    [Fact]
    public async Task ResolveSelected_TheResolveFails_ReportsItAndShowsNoReport()
    {
        var sender = new ResolveSender(new GroupFixture()) { Fail = true };
        var dialogs = new FakeDialogs(_ => ResolveGroupAnswer.Resolve);
        var model = await CreateAsync(sender, dialogs);

        await model.ResolveSelectedCommand.ExecuteAsync(null);

        Assert.Equal("The group couldn't be resolved. The log has the details.", model.Status);
        Assert.Empty(dialogs.Reports);
    }

    [Fact]
    public async Task ResolveSelected_KeeperUnavailable_OpensNoDialog()
    {
        var sender = new ResolveSender(new GroupFixture(keeperAvailable: false));
        var dialogs = new FakeDialogs(_ => ResolveGroupAnswer.Resolve);
        var model = await CreateAsync(sender, dialogs);

        await model.ResolveSelectedCommand.ExecuteAsync(null);

        Assert.Equal(0, dialogs.Shown);
        Assert.Empty(sender.Resolved);
        Assert.Equal("Choose a keeper whose file is available first.", model.Status);
    }

    [Fact]
    public void Dialog_TrashIsOffByDefault_AndNeedsRemoval()
    {
        var group = new GroupFixture();
        var dialog = new ResolveGroupDialogViewModel(group.Preview(group.Keeper, withConflict: false), TestLocalizer.EnUs(), _ => Task.FromResult<DuplicateResolutionPreview?>(null));

        Assert.False(dialog.MoveToTrash);
        Assert.Equal("Resolve", dialog.ResolveText);

        dialog.MoveToTrash = true;

        Assert.True(dialog.Options.MoveToTrash);
        Assert.Equal("Resolve and move 1 files to trash", dialog.ResolveText);
        Assert.Equal(["D:\\Photos\\copy.jpg"], dialog.TrashPaths);
        Assert.Contains("1 files will be moved to the trash", dialog.TrashWarning, StringComparison.Ordinal);

        dialog.RemoveFromLibrary = false;

        Assert.False(dialog.CanMoveToTrash);
        Assert.False(dialog.MoveToTrash);
        Assert.False(dialog.Options.MoveToTrash);
        Assert.Equal("Resolve", dialog.ResolveText);
    }

    [Fact]
    public async Task ResolveSelected_SomeFilesStayed_ShowsTheReportWithEveryFile()
    {
        var group = new GroupFixture();
        var id = Id<DuplicateResolution>.New();
        var third = Id<MediaItem>.New();
        var sender = new ResolveSender(group)
        {
            Members = _ =>
            [
                new(id, group.Keeper, "D:\\keeper.jpg", DuplicateMemberAction.Kept),
                new(id, group.Copy, "D:\\copy.jpg", DuplicateMemberAction.Trashed),
                new(id, third, "N:\\share\\copy.jpg", DuplicateMemberAction.TrashSkipped, "NoTrash"),
            ],
        };
        var dialogs = new FakeDialogs(dialog =>
        {
            dialog.MoveToTrash = true;
            return ResolveGroupAnswer.Resolve;
        });
        var model = await CreateAsync(sender, dialogs);

        await model.ResolveSelectedCommand.ExecuteAsync(null);

        Assert.True(Assert.Single(sender.Resolved).Options.MoveToTrash);
        var report = Assert.Single(dialogs.Reports);
        Assert.Equal(["N:\\share\\copy.jpg", "D:\\copy.jpg"], report.Files.Select(file => file.Path));
        Assert.Equal([true, false], report.Files.Select(file => file.IsProblem));
        Assert.Equal("1 of 2 files stayed where they are. They are removed from the library; nothing was deleted.", report.Intro);
        Assert.Equal("Group resolved: 1 files moved to the trash.", model.Status);
    }

    [Fact]
    public async Task ResolveSelected_EveryFileTrashed_ShowsNoReport()
    {
        var group = new GroupFixture();
        var id = Id<DuplicateResolution>.New();
        var sender = new ResolveSender(group)
        {
            Members = _ => [new(id, group.Keeper, "k", DuplicateMemberAction.Kept), new(id, group.Copy, "c", DuplicateMemberAction.Trashed)],
        };
        var dialogs = new FakeDialogs(dialog =>
        {
            dialog.MoveToTrash = true;
            return ResolveGroupAnswer.Resolve;
        });
        var model = await CreateAsync(sender, dialogs);

        await model.ResolveSelectedCommand.ExecuteAsync(null);

        Assert.Empty(dialogs.Reports);
    }

    [Theory]
    [InlineData("ReadOnly", "Skipped: the file or its drive is read-only")]
    [InlineData("NoTrash", "Skipped: this location has no trash, or the file is too big for it")]
    [InlineData("Unexpected", "Skipped: this location has no trash, or the file is too big for it")]
    public void Report_SkipReasons_AreDescribed(string reason, string expected)
    {
        var report = new TrashReportViewModel(
            [new DuplicateResolutionMember(Id<DuplicateResolution>.New(), Id<MediaItem>.New(), "p", DuplicateMemberAction.TrashSkipped, reason)],
            TestLocalizer.EnUs());

        Assert.Equal(expected, Assert.Single(report.Files).Outcome);
        Assert.True(report.HasProblems);
    }

    private static async Task<DuplicatesViewModel> CreateAsync(ResolveSender sender, FakeDialogs dialogs)
    {
        var model = new DuplicatesViewModel(sender, new FakeBrowserSession(open: false), TestLocalizer.EnUs(), DuplicateTestBed.Comparison(sender), dialogs);
        await model.RefreshAsync();
        await model.Comparison.ShowAsync(model.SelectedGroup!.Summary.Id);
        return model;
    }

    private sealed class GroupFixture(bool keeperAvailable = true)
    {
        public Id<DuplicateGroup> GroupId { get; } = Id<DuplicateGroup>.New();

        public Id<MediaItem> Keeper { get; } = Id<MediaItem>.New();

        public Id<MediaItem> Copy { get; } = Id<MediaItem>.New();

        public DuplicateGroupDetail Detail()
        {
            // The keeper has more user metadata, so the rules suggest it even when its file is unavailable.
            DuplicateMemberDetail[] members =
            [
                new(Keeper, "keeper.jpg", "jpg", 2000, Created, Created, 4032, 3024, null, "D:\\Photos", keeperAvailable, 5, 0, false),
                new(Copy, "copy.jpg", "jpg", 1000, Created, Created, 4032, 3024, null, "D:\\Photos", true, 0, 0, false),
            ];
            var suggestion = keeperAvailable ? KeeperSuggester.Suggest([.. members.Select(member => member.ToCandidate())], null) : new KeeperSuggestion(Keeper, null);
            return new DuplicateGroupDetail(GroupId, DuplicateGroupType.Exact, members, suggestion);
        }

        public DuplicateResolutionPreview Preview(Id<MediaItem> keeper, bool withConflict)
        {
            var keeperMember = Member(keeper);
            var other = Member(keeper == Keeper ? Copy : Keeper);
            IReadOnlyList<MetadataMergeConflict> conflicts = withConflict
                ? [new MetadataMergeConflict(Title, FieldValue.FromText("Rex"), [new MemberFieldValue(other.ItemId, FieldValue.FromText("Max"))])]
                : [];
            return new DuplicateResolutionPreview(GroupId, keeper, [keeperMember, other], conflicts);
        }

        private DuplicateResolutionPreviewMember Member(Id<MediaItem> id) =>
            id == Keeper
                ? new(id, "keeper.jpg", 2000, "D:\\Photos\\keeper.jpg", "D:\\Photos\\keeper.jpg", true)
                : new(id, "copy.jpg", 1000, "D:\\Photos\\copy.jpg", "D:\\Photos\\copy.jpg", true);
    }

    private sealed class FakeDialogs(Func<ResolveGroupDialogViewModel, ResolveGroupAnswer> answer) : IDuplicateResolutionDialogs
    {
        public int Shown { get; private set; }

        public List<TrashReportViewModel> Reports { get; } = [];

        public Task ShowReportAsync(TrashReportViewModel report)
        {
            Reports.Add(report);
            return Task.CompletedTask;
        }

        public Task<ResolveGroupAnswer> ResolveAsync(ResolveGroupDialogViewModel dialog)
        {
            Shown++;
            return Task.FromResult(answer(dialog));
        }

        public Task<bool> ResolveAllAsync(BulkResolveDialogViewModel dialog) => Task.FromResult(false);
    }

    private sealed class ResolveSender(GroupFixture group) : FakeSender
    {
        public List<ResolveDuplicateGroupCommand> Resolved { get; } = [];

        public int Ignored { get; private set; }

        public Func<ResolveDuplicateGroupCommand, IReadOnlyList<DuplicateResolutionMember>>? Members { get; init; }

        public bool Fail { get; init; }

        protected override object? Handle(object request)
        {
            switch (request)
            {
                case GetDuplicateGroupsQuery query:
                    return DuplicateGroupList.Create([new DuplicateGroupSummary(group.GroupId, DuplicateGroupType.Exact, 2, 1000, Created)], query.Sort, query.Filter);
                case GetDuplicateGroupQuery:
                    return group.Detail();
                case GetDuplicateResolutionPreviewQuery preview:
                    return group.Preview(preview.KeeperId, withConflict: true);
                case ResolveDuplicateGroupCommand when Fail:
                    throw new InvalidOperationException("No library is open.");
                case ResolveDuplicateGroupCommand resolve:
                    Resolved.Add(resolve);
                    return new ResolveDuplicateGroupResult(
                        ResolveDuplicateGroupStatus.Resolved,
                        Id<DuplicateResolution>.New(),
                        Members?.Invoke(resolve) ?? [new DuplicateResolutionMember(Id<DuplicateResolution>.New(), group.Keeper, "k", DuplicateMemberAction.Kept), new DuplicateResolutionMember(Id<DuplicateResolution>.New(), group.Copy, "c", DuplicateMemberAction.Retained)],
                        null);
                case IgnoreDuplicateGroupCommand:
                    Ignored++;
                    return Id<DuplicateResolution>.New();
                default:
                    return base.Handle(request);
            }
        }
    }
}
