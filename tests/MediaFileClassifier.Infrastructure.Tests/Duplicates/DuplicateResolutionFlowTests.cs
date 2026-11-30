using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Import;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.UseCases.Duplicates;
using MediaFileClassifier.UseCases.Duplicates.DetectDuplicates;
using MediaFileClassifier.UseCases.Duplicates.Resolution;
using MediaFileClassifier.UseCases.Duplicates.Resolution.IgnoreDuplicateGroup;
using MediaFileClassifier.UseCases.Duplicates.Resolution.ResolutionPreview;
using MediaFileClassifier.UseCases.Duplicates.Resolution.ResolveDuplicateGroup;
using MediaFileClassifier.UseCases.Exclusions.ExcludeItems;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Infrastructure.Tests.Duplicates;

/// <summary>
/// Duplicate resolution actions (E12-S04) against a real library and job system: ignoring, the resolution log and the
/// full detection pass afterwards.
/// </summary>
public sealed class DuplicateResolutionFlowTests : IAsyncLifetime
{
    private readonly FakeFileTrash trash = new();
    private ImportTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        bed = await ImportTestBed.CreateAsync(configure: services => services.AddSingleton<IFileTrash>(trash));

    public async ValueTask DisposeAsync() => await bed.DisposeAsync();

    [Fact]
    public async Task Ignore_OpenGroup_IsIgnoredAndLoggedWithEveryMember()
    {
        var items = await AddCopiesAsync(3, hash: 7);
        var group = await SingleGroupAsync();

        var entryId = await bed.Sender.Send(new IgnoreDuplicateGroupCommand(group.Id), Token);

        Assert.NotNull(entryId);
        Assert.Equal(DuplicateGroupState.Ignored, (await bed.Library.Duplicates.GetAsync(group.Id, Token))!.State);
        var entry = (await bed.Library.DuplicateResolutions.GetAsync(entryId.Value, Token))!;
        Assert.Equal(DuplicateResolutionKind.Ignored, entry.Resolution.Kind);
        Assert.Equal(group.Id, entry.Resolution.GroupId);
        Assert.Null(entry.Resolution.KeeperId);
        Assert.Equal(items.Select(item => item.Id).ToHashSet(), entry.Members.Select(member => member.ItemId).ToHashSet());
        Assert.All(entry.Members, member => Assert.Equal(DuplicateMemberAction.Ignored, member.Action));
        Assert.All(entry.Members, member => Assert.EndsWith(".jpg", member.Path, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ignore_ThenFullDetectionPass_GroupStaysIgnoredAndIsNotSuggested()
    {
        await AddCopiesAsync(2, hash: 7);
        await AddCopiesAsync(2, hash: 8, first: 10);
        var groups = await bed.Library.Duplicates.GetGroupsAsync(null, 0, 10, Token);
        var ignored = groups[0];
        await bed.Sender.Send(new IgnoreDuplicateGroupCommand(ignored.Id), Token);

        var pass = await bed.Sender.Send(new DetectDuplicatesCommand(), Token);
        await bed.WaitUntilIdleAsync();

        Assert.Equal(DetectDuplicatesOutcome.Started, pass.Outcome);
        Assert.Equal(DuplicateGroupState.Ignored, (await bed.Library.Duplicates.GetAsync(ignored.Id, Token))!.State);
        Assert.Equal(1, await bed.Library.Duplicates.CountAsync(DuplicateGroupState.Open, Token));
        Assert.DoesNotContain(ignored.Id, (await bed.Library.Duplicates.GetSummariesAsync(DuplicateGroupState.Open, Token)).Select(summary => summary.Id));
    }

    [Fact]
    public async Task Ignore_NotOpenOrUnknownGroup_DoesNothing()
    {
        await AddCopiesAsync(2, hash: 7);
        var group = await SingleGroupAsync();
        await bed.Sender.Send(new IgnoreDuplicateGroupCommand(group.Id), Token);

        var again = await bed.Sender.Send(new IgnoreDuplicateGroupCommand(group.Id), Token);
        var unknown = await bed.Sender.Send(new IgnoreDuplicateGroupCommand(Id<DuplicateGroup>.New()), Token);

        Assert.Null(again);
        Assert.Null(unknown);
        Assert.Equal(1, await bed.Library.DuplicateResolutions.CountAsync(Token));
    }

    [Fact]
    public async Task Ignore_NewMemberJoins_GroupOpensAgain()
    {
        await AddCopiesAsync(2, hash: 7);
        var group = await SingleGroupAsync();
        await bed.Sender.Send(new IgnoreDuplicateGroupCommand(group.Id), Token);

        await AddCopiesAsync(1, hash: 7, first: 20);

        Assert.Equal(DuplicateGroupState.Open, (await bed.Library.Duplicates.GetAsync(group.Id, Token))!.State);
    }

    [Fact]
    public async Task Resolve_RemoveOthers_OnlyTheKeeperIsFoundInSearch_AndEveryMemberIsLogged()
    {
        var items = await AddCopiesAsync(3, hash: 7);
        await TagAsync(items, "terrier");
        var group = await SingleGroupAsync();
        var keeper = items[1];

        var result = await ResolveAsync(group, keeper, DuplicateResolutionOptions.Default);

        Assert.Equal(ResolveDuplicateGroupStatus.Resolved, result.Status);
        Assert.Equal([keeper.Id], await FoundAsync("terrier"));
        var entry = (await bed.Library.DuplicateResolutions.GetAsync(result.ResolutionId!.Value, Token))!;
        Assert.Equal(DuplicateResolutionKind.Resolved, entry.Resolution.Kind);
        Assert.Equal(keeper.Id, entry.Resolution.KeeperId);
        Assert.True(entry.Resolution.RemovedFromLibrary);
        Assert.False(entry.Resolution.TrashRequested);
        Assert.Equal(keeper.Id, entry.Members[0].ItemId);
        Assert.Equal(DuplicateMemberAction.Kept, entry.Members[0].Action);
        Assert.Equal(
            items.Where(item => item.Id != keeper.Id).Select(item => item.Id).ToHashSet(),
            entry.Members.Where(member => member.Action == DuplicateMemberAction.Removed).Select(member => member.ItemId).ToHashSet());
        Assert.Empty(result.Problems);
        var summaries = await bed.Library.Items.GetSummariesByIdsAsync([.. items.Select(item => item.Id)], Token);
        Assert.Equal([keeper.Id], summaries.Where(summary => summary.Status != MediaItemStatus.Excluded).Select(summary => summary.Id));
    }

    [Fact]
    public async Task Resolve_WithoutRemoval_KeepsEveryMember_MergesAndMarksTheGroupResolved()
    {
        var items = await AddCopiesAsync(2, hash: 7);
        await TagAsync([items[1]], "terrier");
        var group = await SingleGroupAsync();

        var result = await ResolveAsync(group, items[0], new DuplicateResolutionOptions(RemoveFromLibrary: false));

        Assert.Equal(ResolveDuplicateGroupStatus.Resolved, result.Status);
        Assert.Equal(DuplicateGroupState.Resolved, (await bed.Library.Duplicates.GetAsync(group.Id, Token))!.State);
        Assert.Equal([DuplicateMemberAction.Kept, DuplicateMemberAction.Retained], result.Members.Select(member => member.Action));
        Assert.Equal(items.Select(item => item.Id).ToHashSet(), (await FoundAsync("terrier")).ToHashSet());
        var entry = (await bed.Library.DuplicateResolutions.GetAsync(result.ResolutionId!.Value, Token))!;
        Assert.Equal(["terrier"], entry.Resolution.Merge!.AddedTags.Select(tag => tag.Value));
    }

    [Fact]
    public async Task Resolve_WithAConflictChoice_TheKeeperTakesThePickedValue()
    {
        var items = await AddCopiesAsync(2, hash: 7);
        await SetTitleAsync(items[0], "Rex");
        await SetTitleAsync(items[1], "Max");
        var group = await SingleGroupAsync();
        var preview = await bed.Sender.Send(new GetDuplicateResolutionPreviewQuery(group.Id, items[0].Id), Token);
        var conflict = Assert.Single(preview!.Conflicts);

        await bed.Sender.Send(
            new ResolveDuplicateGroupCommand(
                group.Id,
                items[0].Id,
                DuplicateResolutionOptions.Default,
                new Dictionary<DescriptiveField, FieldValue> { [conflict.Field] = conflict.Alternatives[0].Value }),
            Token);

        Assert.Equal("Max", (await TitleAsync(items[0]))?.Text);
    }

    [Fact]
    public async Task Preview_ListsTheKeeperFirstWithPathsAndConflicts_AndWritesNothing()
    {
        var items = await AddCopiesAsync(3, hash: 7);
        await SetTitleAsync(items[0], "Rex");
        await SetTitleAsync(items[2], "Max");
        var group = await SingleGroupAsync();

        var preview = await bed.Sender.Send(new GetDuplicateResolutionPreviewQuery(group.Id, items[2].Id), Token);

        Assert.NotNull(preview);
        Assert.Equal(items[2].Id, preview.Keeper.ItemId);
        Assert.Equal(new HashSet<Id<MediaItem>> { items[0].Id, items[1].Id }, preview.Others.Select(member => member.ItemId).ToHashSet());
        Assert.All(preview.Members, member => Assert.True(member.IsAvailable));
        Assert.All(preview.Members, member => Assert.EndsWith(".jpg", member.FullPath, StringComparison.Ordinal));
        var conflict = Assert.Single(preview.Conflicts);
        Assert.Equal("Max", conflict.KeeperValue.Text);
        Assert.Equal("Rex", Assert.Single(conflict.Alternatives).Value.Text);
        Assert.Equal("Max", (await TitleAsync(items[2]))?.Text);
        Assert.Null(await bed.Sender.Send(new GetDuplicateResolutionPreviewQuery(group.Id, Id<MediaItem>.New()), Token));
    }

    [Fact]
    public async Task Resolve_InvalidRequests_ChangeNothing()
    {
        var items = await AddCopiesAsync(2, hash: 7);
        var group = await SingleGroupAsync();
        await bed.Sender.Send(new ExcludeItemsCommand([items[1].Id]), Token);

        var notMember = await ResolveAsync(group, bed.LibraryBed.NewItem(50), DuplicateResolutionOptions.Default);
        var unavailable = await ResolveAsync(group, items[1], DuplicateResolutionOptions.Default);
        var unknown = await bed.Sender.Send(new ResolveDuplicateGroupCommand(Id<DuplicateGroup>.New(), items[0].Id, DuplicateResolutionOptions.Default), Token);

        Assert.Equal(ResolveDuplicateGroupStatus.KeeperNotMember, notMember.Status);
        Assert.Equal(ResolveDuplicateGroupStatus.KeeperUnavailable, unavailable.Status);
        Assert.Equal(ResolveDuplicateGroupStatus.GroupNotOpen, unknown.Status);
        Assert.Equal(0, await bed.Library.DuplicateResolutions.CountAsync(Token));
        Assert.NotEqual(MediaItemStatus.Excluded, Assert.Single(await bed.Library.Items.GetSummariesByIdsAsync([items[0].Id], Token)).Status);
    }

    [Fact]
    public async Task Resolve_AlreadyResolvedGroup_IsRefused()
    {
        var items = await AddCopiesAsync(2, hash: 7);
        var group = await SingleGroupAsync();
        await ResolveAsync(group, items[0], new DuplicateResolutionOptions(RemoveFromLibrary: false));

        var again = await ResolveAsync(group, items[0], DuplicateResolutionOptions.Default);

        Assert.Equal(ResolveDuplicateGroupStatus.GroupNotOpen, again.Status);
        Assert.Equal(1, await bed.Library.DuplicateResolutions.CountAsync(Token));
    }

    [Fact]
    public async Task Resolve_WithoutTheTrashOption_NeverCallsTheTrash()
    {
        var items = await AddCopiesAsync(3, hash: 7);
        await ResolveAsync(await SingleGroupAsync(), items[0], DuplicateResolutionOptions.Default);
        await AddCopiesAsync(2, hash: 8, first: 10);
        var second = (await bed.Library.Duplicates.GetGroupsAsync(DuplicateGroupState.Open, 0, 10, Token)).Single();
        var secondKeeper = (await bed.Library.Duplicates.GetMembersAsync(second.Id, Token))[0].ItemId;

        await bed.Sender.Send(new ResolveDuplicateGroupCommand(second.Id, secondKeeper, new DuplicateResolutionOptions(RemoveFromLibrary: false)), Token);

        Assert.Empty(trash.Calls);
    }

    [Fact]
    public async Task Resolve_WithTheTrashOption_TrashesOnlyTheOthers_AndLogsEachFile()
    {
        var items = await AddCopiesAsync(3, hash: 7);
        var group = await SingleGroupAsync();
        var keeper = items[2];

        var result = await ResolveAsync(group, keeper, new DuplicateResolutionOptions(MoveToTrash: true));

        var call = Assert.Single(trash.Calls);
        Assert.Equal(2, call.Count);
        Assert.DoesNotContain(call, path => path.EndsWith(keeper.Path.FileName, StringComparison.Ordinal));
        Assert.Empty(result.Problems);
        var entry = (await bed.Library.DuplicateResolutions.GetAsync(result.ResolutionId!.Value, Token))!;
        Assert.True(entry.Resolution.TrashRequested);
        Assert.Equal(DuplicateMemberAction.Kept, entry.Members.Single(member => member.ItemId == keeper.Id).Action);
        Assert.Equal(2, entry.Members.Count(member => member.Action == DuplicateMemberAction.Trashed));
        Assert.Equal(call.ToHashSet(), entry.Members.Where(member => member.Action == DuplicateMemberAction.Trashed).Select(member => member.Path).ToHashSet());
    }

    [Fact]
    public async Task Resolve_TrashRefusesOrFails_FilesAreReportedWithTheirReason_AndStayRemoved()
    {
        var items = await AddCopiesAsync(3, hash: 7);
        var group = await SingleGroupAsync();
        var paths = await DuplicateMemberPaths.GetAsync(bed.Library, [items[1].Id, items[2].Id], Token);
        var refused = paths[items[1].Id].FullPath!;
        var failed = paths[items[2].Id].FullPath!;
        trash.Results[refused] = TrashResult.Skipped(refused, TrashSkipReason.NoTrash);
        trash.Results[failed] = TrashResult.Failed(failed, "In use");

        var result = await ResolveAsync(group, items[0], new DuplicateResolutionOptions(MoveToTrash: true));

        Assert.Empty(trash.Moved);
        Assert.Equal(2, result.Problems.Count);
        var entry = (await bed.Library.DuplicateResolutions.GetAsync(result.ResolutionId!.Value, Token))!;
        var skipped = entry.Members.Single(member => member.ItemId == items[1].Id);
        var error = entry.Members.Single(member => member.ItemId == items[2].Id);
        Assert.Equal((DuplicateMemberAction.TrashSkipped, "NoTrash"), (skipped.Action, skipped.Reason));
        Assert.Equal((DuplicateMemberAction.TrashFailed, "In use"), (error.Action, error.Reason));
        var summaries = await bed.Library.Items.GetSummariesByIdsAsync([items[1].Id, items[2].Id], Token);
        Assert.All(summaries, summary => Assert.Equal(MediaItemStatus.Excluded, summary.Status));
    }

    [Fact]
    public async Task Resolve_WithTheTrashOption_AMissingMembersPathIsNeverHandedToTheTrash()
    {
        var items = await AddCopiesAsync(3, hash: 7);
        var group = await SingleGroupAsync();
        items[2].ChangeStatus(MediaItemStatus.Missing, DateTimeOffset.UtcNow);
        await bed.Library.Items.UpdateAsync(items[2], Token);

        var result = await ResolveAsync(group, items[0], new DuplicateResolutionOptions(MoveToTrash: true));

        var call = Assert.Single(trash.Calls);
        Assert.Single(call);
        var missing = result.Members.Single(member => member.ItemId == items[2].Id);
        Assert.Equal((DuplicateMemberAction.TrashSkipped, "NotFound"), (missing.Action, missing.Reason));
        Assert.DoesNotContain(missing.Path, call);
    }

    private async Task<IReadOnlyList<MediaItem>> AddCopiesAsync(int count, UInt128 hash, int first = 1)
    {
        var items = Enumerable.Range(first, count).Select(number =>
        {
            var item = bed.LibraryBed.NewItem(number);
            item.SetHashes(new FileHashes { ContentHash = hash });
            return item;
        }).ToList();
        await bed.Library.Items.AddRangeAsync(items, Token);
        await ReconcileAsync();
        return items;
    }

    private async Task ReconcileAsync()
    {
        while ((await bed.Library.Duplicates.ReconcileAsync(DuplicateGroupMaintainer.BatchSize, DateTimeOffset.UtcNow, Token)).Hashes > 0)
        {
        }
    }

    private async Task<DuplicateGroup> SingleGroupAsync() =>
        Assert.Single(await bed.Library.Duplicates.GetGroupsAsync(null, 0, 10, Token));

    private Task<ResolveDuplicateGroupResult> ResolveAsync(DuplicateGroup group, MediaItem keeper, DuplicateResolutionOptions options) =>
        bed.Sender.Send(new ResolveDuplicateGroupCommand(group.Id, keeper.Id, options), Token);

    private Task<EditMetadataResult> TagAsync(IEnumerable<MediaItem> items, string tag) =>
        bed.Sender.Send(new EditMetadataCommand([.. items.Select(item => item.Id)], [new MetadataEdit.AddTag(tag)]), Token);

    private Task<EditMetadataResult> SetTitleAsync(MediaItem item, string title) =>
        bed.Sender.Send(new EditMetadataCommand([item.Id], [new MetadataEdit.SetField(DescriptiveField.Title, FieldValue.FromText(title))]), Token);

    private async Task<FieldValue?> TitleAsync(MediaItem item) =>
        (await bed.Library.Metadata.GetManyAsync([item.Id], Token))[item.Id].GetEffectiveValue(DescriptiveField.Title)?.Value;

    private async Task<IReadOnlyList<Id<MediaItem>>> FoundAsync(string word) =>
        [.. (await bed.Library.Search.FindKeywordMatchesAsync(SearchStoreTests.Search(word), Token)).Matches.Select(match => match.ItemId)];
}
