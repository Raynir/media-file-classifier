#pragma warning disable RS0030 // wall-clock reads in test data or the real clock for the code under test, MFC-1137
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Import;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.UseCases.Duplicates;
using MediaFileClassifier.UseCases.Duplicates.DetectDuplicates;
using MediaFileClassifier.UseCases.Duplicates.Resolution;
using MediaFileClassifier.UseCases.Duplicates.Resolution.IgnoreDuplicateGroup;
using MediaFileClassifier.UseCases.Duplicates.Resolution.ResolutionPreview;
using MediaFileClassifier.UseCases.Duplicates.MergeMetadata;
using MediaFileClassifier.UseCases.Duplicates.Resolution.BulkResolution;
using MediaFileClassifier.UseCases.Duplicates.Resolution.ResolutionHistory;
using MediaFileClassifier.UseCases.Duplicates.Resolution.ResolveDuplicateGroup;
using MediaFileClassifier.UseCases.Duplicates.Resolution.UndoDuplicateResolution;
using MediaFileClassifier.UseCases.Exclusions.ExcludeItems;
using MediaFileClassifier.UseCases.Exclusions.RestoreExcludedItems;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediatR;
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

        Assert.Equal(1, Assert.Single(await bed.Library.MetadataHistory.GetOperationsAsync([MetadataOperationKind.DuplicateMerge], 0, 10, Token)).ItemCount);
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

    [Fact]
    public async Task Resolve_WithTheTrashOptionButNoTrashOnThePlatform_EveryFileIsSkipped_AndStaysOnDisk()
    {
        await bed.DisposeAsync();
        bed = await ImportTestBed.CreateAsync();
        var kept = bed.Copy(Testing.Media.SampleMedia.JpegWithExif, Path.Combine("a", "IMG_1.jpg"));
        var other = bed.Copy(Testing.Media.SampleMedia.JpegWithExif, Path.Combine("b", "IMG_1.jpg"));
        await bed.ImportAsync();
        await bed.WaitUntilIdleAsync();
        await ReconcileAsync();
        var items = await bed.ItemsAsync();
        var keeper = items.Single(item => item.Path.Value.StartsWith('a'));

        var result = await ResolveAsync(await SingleGroupAsync(), keeper, new DuplicateResolutionOptions(MoveToTrash: true));

        var skipped = Assert.Single(result.Members, member => member.Action != DuplicateMemberAction.Kept);
        Assert.Equal((DuplicateMemberAction.TrashSkipped, "NoTrash"), (skipped.Action, skipped.Reason));
        Assert.Single(result.Problems);
        Assert.True(File.Exists(kept));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public async Task Resolve_WithTheTrashOption_NothingIsEverDeletedPermanently_WhenTheTrashRefuses()
    {
        var kept = bed.Copy(Testing.Media.SampleMedia.JpegWithExif, Path.Combine("a", "IMG_1.jpg"));
        var other = bed.Copy(Testing.Media.SampleMedia.JpegWithExif, Path.Combine("b", "IMG_1.jpg"));
        trash.Results[other] = TrashResult.Skipped(other, TrashSkipReason.ReadOnly);
        await bed.ImportAsync();
        await bed.WaitUntilIdleAsync();
        await ReconcileAsync();
        var keeper = (await bed.ItemsAsync()).Single(item => item.Path.Value.StartsWith('a'));

        var result = await ResolveAsync(await SingleGroupAsync(), keeper, new DuplicateResolutionOptions(MoveToTrash: true));

        Assert.Empty(trash.Moved);
        Assert.Single(result.Problems);
        Assert.True(File.Exists(kept));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public async Task Undo_Resolved_RemovedMembersComeBack_TheMergeIsReverted_AndTheEntryIsUndone()
    {
        bed.LibraryBed.ChecksHistory = false; // A removed item loses its history (D1173) and comes back with its user values.
        var items = await AddCopiesAsync(3, hash: 7);
        await TagAsync([items[1]], "terrier");
        await SetTitleAsync(items[2], "Beach");
        await bed.Library.Items.SetFavoriteAsync([items[2].Id], true, DateTimeOffset.UtcNow, Token);
        var group = await SingleGroupAsync();
        var resolved = await ResolveAsync(group, items[0], DuplicateResolutionOptions.Default);
        Assert.Equal(FieldValue.FromText("Beach"), await TitleAsync(items[0]));

        var undo = await bed.Sender.Send(new UndoDuplicateResolutionCommand(resolved.ResolutionId!.Value), Token);

        Assert.Equal(UndoDuplicateResolutionStatus.Undone, undo.Status);
        Assert.Equal(2, undo.Restored!.Missing + undo.Restored.Imported);
        var summaries = await bed.Library.Items.GetSummariesByIdsAsync([.. items.Select(item => item.Id)], Token);
        Assert.DoesNotContain(summaries, summary => summary.Status == MediaItemStatus.Excluded);
        Assert.False(summaries.Single(summary => summary.Id == items[0].Id).IsFavorite);
        Assert.DoesNotContain("terrier", await UserTagsAsync(items[0]));
        Assert.Null(await TitleAsync(items[0]));
        Assert.True((await bed.Library.DuplicateResolutions.GetAsync(resolved.ResolutionId.Value, Token))!.Resolution.IsUndone);
    }

    [Fact]
    public async Task Resolve_MembersCollections_AreCombinedOnTheKeeper_AndUndoTakesItOutAgain()
    {
        var items = await AddCopiesAsync(3, hash: 7);
        var now = DateTimeOffset.UtcNow;
        Collection shared = Collection.Create("Shared", now), wedding = Collection.Create("Wedding", now), trips = Collection.Create("Trips", now);
        foreach (var collection in new[] { shared, wedding, trips })
        {
            await bed.Library.Collections.AddAsync(collection, Token);
        }

        await bed.Library.Collections.AddMembershipsAsync(
            [new(shared.Id, items[0].Id), new(shared.Id, items[1].Id), new(wedding.Id, items[1].Id), new(trips.Id, items[2].Id), new(wedding.Id, items[2].Id)],
            now,
            Token);
        var group = await SingleGroupAsync();

        var resolved = await ResolveAsync(group, items[0], DuplicateResolutionOptions.Default);

        Assert.Equal(new[] { wedding.Id, trips.Id }.ToHashSet(), resolved.Merge!.AddedCollections.ToHashSet());
        Assert.Equal(new[] { shared.Id, wedding.Id, trips.Id }.ToHashSet(), await CollectionsOfAsync(items[0]));
        var logged = (await bed.Library.DuplicateResolutions.GetAsync(resolved.ResolutionId!.Value, Token))!.Resolution.Merge!;
        Assert.Equal(new[] { wedding.Id, trips.Id }.ToHashSet(), logged.AddedCollections.ToHashSet());

        var undo = await bed.Sender.Send(new UndoDuplicateResolutionCommand(resolved.ResolutionId.Value), Token);

        Assert.Equal(new[] { wedding.Id, trips.Id }.ToHashSet(), undo.Revert!.RemovedCollections.ToHashSet());
        Assert.Equal(new[] { shared.Id }.ToHashSet(), await CollectionsOfAsync(items[0]));
        Assert.Equal(new[] { shared.Id, wedding.Id }.ToHashSet(), await CollectionsOfAsync(items[1]));
        Assert.Equal(new[] { trips.Id, wedding.Id }.ToHashSet(), await CollectionsOfAsync(items[2]));
    }

    [Fact]
    public async Task Undo_EditsMadeAfterTheMerge_Stay()
    {
        bed.LibraryBed.ChecksHistory = false; // A removed item loses its history (D1173) and comes back with its user values.
        var items = await AddCopiesAsync(2, hash: 7);
        await SetTitleAsync(items[1], "Beach");
        await TagAsync([items[1]], "terrier");
        var group = await SingleGroupAsync();
        var resolved = await ResolveAsync(group, items[0], DuplicateResolutionOptions.Default);
        await SetTitleAsync(items[0], "Sunset");

        var undo = await bed.Sender.Send(new UndoDuplicateResolutionCommand(resolved.ResolutionId!.Value), Token);

        Assert.Equal([DescriptiveField.Title], undo.Revert!.KeptFields);
        Assert.Equal(FieldValue.FromText("Sunset"), await TitleAsync(items[0]));
        Assert.Single(undo.Revert.RemovedTags);
    }

    [Fact]
    public async Task Undo_ResolvedWithoutRemoval_OpensTheGroupAgain()
    {
        var items = await AddCopiesAsync(2, hash: 7);
        var group = await SingleGroupAsync();
        var resolved = await ResolveAsync(group, items[0], new DuplicateResolutionOptions(RemoveFromLibrary: false));

        var undo = await bed.Sender.Send(new UndoDuplicateResolutionCommand(resolved.ResolutionId!.Value), Token);

        Assert.Equal(UndoDuplicateResolutionStatus.Undone, undo.Status);
        Assert.Null(undo.Restored);
        Assert.Equal(DuplicateGroupState.Open, (await bed.Library.Duplicates.GetAsync(group.Id, Token))!.State);
    }

    [Fact]
    public async Task Undo_Ignored_MarksTheGroupAsDuplicatesAgain()
    {
        await AddCopiesAsync(2, hash: 7);
        var group = await SingleGroupAsync();
        var ignored = await bed.Sender.Send(new IgnoreDuplicateGroupCommand(group.Id), Token);

        var undo = await bed.Sender.Send(new UndoDuplicateResolutionCommand(ignored!.Value), Token);

        Assert.Equal(UndoDuplicateResolutionStatus.Undone, undo.Status);
        Assert.Equal(DuplicateGroupState.Open, (await bed.Library.Duplicates.GetAsync(group.Id, Token))!.State);
    }

    [Fact]
    public async Task Undo_WhileTheLibraryIsClosing_LeavesTheEntryToBeUndoneLater()
    {
        var items = await AddCopiesAsync(2, hash: 7);
        var group = await SingleGroupAsync();
        var resolved = await ResolveAsync(group, items[0], DuplicateResolutionOptions.Default);
        var command = new UndoDuplicateResolutionCommand(resolved.ResolutionId!.Value);

        using (await bed.Services.GetRequiredService<LibraryWorkRegistry>().StopAsync(bed.Library))
        {
            Assert.Equal(UndoDuplicateResolutionStatus.NotFound, (await bed.Sender.Send(command, Token)).Status);
        }

        Assert.Equal(UndoDuplicateResolutionStatus.Undone, (await bed.Sender.Send(command, Token)).Status);
    }

    [Fact]
    public async Task Undo_TwiceOrUnknown_IsRefusedAndChangesNothing()
    {
        var items = await AddCopiesAsync(2, hash: 7);
        var group = await SingleGroupAsync();
        var resolved = await ResolveAsync(group, items[0], DuplicateResolutionOptions.Default);
        await bed.Sender.Send(new UndoDuplicateResolutionCommand(resolved.ResolutionId!.Value), Token);
        await bed.Sender.Send(new ExcludeItemsCommand([items[1].Id]), Token);

        var again = await bed.Sender.Send(new UndoDuplicateResolutionCommand(resolved.ResolutionId.Value), Token);
        var unknown = await bed.Sender.Send(new UndoDuplicateResolutionCommand(Id<DuplicateResolution>.New()), Token);

        Assert.Equal(UndoDuplicateResolutionStatus.AlreadyUndone, again.Status);
        Assert.Equal(UndoDuplicateResolutionStatus.NotFound, unknown.Status);
        Assert.Equal(MediaItemStatus.Excluded, (await bed.Library.Items.GetSummariesByIdsAsync([items[1].Id], Token)).Single().Status);
    }

    [Fact]
    public async Task Undo_TrashedMember_TurnsMissing_AndTheHistoryKeepsItsPath()
    {
        var items = await AddCopiesAsync(2, hash: 7);
        var group = await SingleGroupAsync();
        var resolved = await ResolveAsync(group, items[0], new DuplicateResolutionOptions(MoveToTrash: true));

        await bed.Sender.Send(new UndoDuplicateResolutionCommand(resolved.ResolutionId!.Value), Token);

        Assert.Equal(MediaItemStatus.Missing, (await bed.Library.Items.GetSummariesByIdsAsync([items[1].Id], Token)).Single().Status);
        var history = await bed.Sender.Send(new GetDuplicateResolutionHistoryQuery(), Token);
        var entry = Assert.Single(history.Entries);
        Assert.Equal(1, history.TotalCount);
        Assert.True(entry.Resolution.IsUndone);
        var trashed = entry.Members.Single(member => member.Action == DuplicateMemberAction.Trashed);
        Assert.Equal(Assert.Single(trash.Moved), trashed.Path);
    }

    [Fact]
    public async Task History_ListsEntriesNewestFirst_InPages()
    {
        await AddCopiesAsync(2, hash: 7);
        await AddCopiesAsync(2, hash: 8, first: 10);
        var groups = await bed.Library.Duplicates.GetGroupsAsync(null, 0, 10, Token);
        var first = await bed.Sender.Send(new IgnoreDuplicateGroupCommand(groups[0].Id), Token);
        var second = await bed.Sender.Send(new IgnoreDuplicateGroupCommand(groups[1].Id), Token);

        var page = await bed.Sender.Send(new GetDuplicateResolutionHistoryQuery(0, 1), Token);
        var next = await bed.Sender.Send(new GetDuplicateResolutionHistoryQuery(1, 1), Token);

        Assert.Equal(2, page.TotalCount);
        Assert.Equal(second, Assert.Single(page.Entries).Resolution.Id);
        Assert.Equal(first, Assert.Single(next.Entries).Resolution.Id);
    }

    [Fact]
    public async Task Resolve_GroupChangedElsewhereDuringTheMerge_TheMergeIsReverted_AndTheOthersStay()
    {
        var race = new AfterMerge();
        await bed.DisposeAsync();
        bed = await ImportTestBed.CreateAsync(configure: services => services
            .AddSingleton<IFileTrash>(trash)
            .AddSingleton<IPipelineBehavior<MergeMetadataCommand, MergeMetadataResult>>(race));
        var items = await AddCopiesAsync(2, hash: 7);
        await TagAsync([items[1]], "terrier");
        var group = await SingleGroupAsync();
        race.Then = () => bed.Sender.Send(new IgnoreDuplicateGroupCommand(group.Id), Token);

        var result = await ResolveAsync(group, items[0], DuplicateResolutionOptions.Default);

        Assert.Equal(ResolveDuplicateGroupStatus.GroupNotOpen, result.Status);
        Assert.DoesNotContain("terrier", await UserTagsAsync(items[0]));
        Assert.Equal(DuplicateResolutionKind.Ignored, Assert.Single((await bed.Sender.Send(new GetDuplicateResolutionHistoryQuery(), Token)).Entries).Resolution.Kind);
        var summaries = await bed.Library.Items.GetSummariesByIdsAsync([.. items.Select(item => item.Id)], Token);
        Assert.All(summaries, summary => Assert.NotEqual(MediaItemStatus.Excluded, summary.Status));
    }

    [Fact]
    public async Task Trash_FileRestoredAtTheSamePath_StaysRemovedAfterAScan_UntilTheResolutionIsUndone()
    {
        bed.Copy(Testing.Media.SampleMedia.JpegWithExif, Path.Combine("a", "IMG_1.jpg"));
        bed.Copy(Testing.Media.SampleMedia.JpegWithExif, Path.Combine("b", "IMG_1.jpg"));
        await bed.ImportAsync();
        await bed.WaitUntilIdleAsync();
        await ReconcileAsync();
        var group = await SingleGroupAsync();
        var items = await bed.ItemsAsync();
        var keeper = items.Single(item => item.Path.Value.StartsWith('a'));
        var other = items.Single(item => item.Id != keeper.Id);
        var resolved = await ResolveAsync(group, keeper, new DuplicateResolutionOptions(MoveToTrash: true));

        // The fake trash leaves the file where it was: the same as restoring it from the system trash.
        await bed.ImportAsync();
        await bed.WaitUntilIdleAsync();
        var afterScan = await StatusAsync(other);
        await bed.Sender.Send(new UndoDuplicateResolutionCommand(resolved.ResolutionId!.Value), Token);
        await bed.WaitUntilIdleAsync();

        Assert.Equal(MediaItemStatus.Excluded, afterScan);
        Assert.NotEqual(MediaItemStatus.Excluded, await StatusAsync(other));
        Assert.NotEqual(MediaItemStatus.Missing, await StatusAsync(other));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Bulk_ResolvesEveryExactGroupWithItsSuggestedKeeper_WithAndWithoutTheTrash(bool moveToTrash)
    {
        var first = await AddCopiesAsync(3, hash: 7);
        var second = await AddCopiesAsync(2, hash: 8, first: 10);
        await SetTitleAsync(first[0], "Rex");
        await SetTitleAsync(first[1], "Max");

        var plan = await bed.Sender.Send(new GetBulkResolutionPlanQuery(), Token);
        var result = await bed.Sender.Send(new ResolveExactGroupsCommand(plan.Groups, new DuplicateResolutionOptions(MoveToTrash: moveToTrash)), Token);

        Assert.Equal(2, plan.Groups.Count);
        Assert.Equal(3, plan.FileCount);
        Assert.Equal(2, result.ResolvedGroups);
        Assert.Equal(0, result.SkippedGroups);
        Assert.Equal(0, await bed.Library.Duplicates.CountAsync(DuplicateGroupState.Open, Token));
        Assert.Equal(2, await bed.Library.DuplicateResolutions.CountAsync(Token));
        var keepers = plan.Groups.Select(group => group.KeeperId).ToHashSet();
        var summaries = await bed.Library.Items.GetSummariesByIdsAsync([.. first.Concat(second).Select(item => item.Id)], Token);
        Assert.Equal(keepers, summaries.Where(summary => summary.Status != MediaItemStatus.Excluded).Select(summary => summary.Id).ToHashSet());
        if (moveToTrash)
        {
            Assert.Equal(plan.Paths.Order(), trash.Moved.Order());
            Assert.Equal(3, result.Members.Count(member => member.Action == DuplicateMemberAction.Trashed));
        }
        else
        {
            Assert.Empty(trash.Calls);
            Assert.Equal(3, result.Members.Count(member => member.Action == DuplicateMemberAction.Removed));
        }

        // Conflicts keep the keeper's value (D594): "Rex" and "Max" were both edits, and the keeper keeps its own.
        var firstKeeper = first.Single(item => keepers.Contains(item.Id));
        var keeperTitle = await TitleAsync(firstKeeper);
        Assert.Equal(firstKeeper == first[1] ? FieldValue.FromText("Max") : FieldValue.FromText("Rex"), keeperTitle);
    }

    [Fact]
    public async Task Bulk_CountsAsRunningWork_UntilItEnds()
    {
        await AddCopiesAsync(2, hash: 7);
        await AddCopiesAsync(2, hash: 8, first: 10);
        var work = bed.Services.GetRequiredService<LibraryWorkRegistry>();
        List<bool> seen = [];
        trash.Moving = () => seen.Add(work.HasRunningWork);
        var plan = await bed.Sender.Send(new GetBulkResolutionPlanQuery(), Token);
        Assert.False(work.HasRunningWork);

        await bed.Sender.Send(new ResolveExactGroupsCommand(plan.Groups, new DuplicateResolutionOptions(MoveToTrash: true)), Token);

        Assert.Equal([true, true], seen);
        Assert.False(work.HasRunningWork);
    }

    [Fact]
    public async Task Bulk_GroupChangedSinceThePlan_IsSkipped()
    {
        await AddCopiesAsync(2, hash: 7);
        await AddCopiesAsync(2, hash: 8, first: 10);
        var plan = await bed.Sender.Send(new GetBulkResolutionPlanQuery(), Token);
        await bed.Sender.Send(new IgnoreDuplicateGroupCommand(plan.Groups[0].GroupId), Token);

        var result = await bed.Sender.Send(new ResolveExactGroupsCommand(plan.Groups, DuplicateResolutionOptions.Default), Token);

        Assert.Equal(1, result.ResolvedGroups);
        Assert.Equal(1, result.SkippedGroups);
        Assert.Equal(DuplicateGroupState.Ignored, (await bed.Library.Duplicates.GetAsync(plan.Groups[0].GroupId, Token))!.State);
    }

    [Fact]
    public async Task Undo_RestoringFails_TheEntryIsNotMarkedUndone_AndCanBeUndoneAgain()
    {
        var fail = new FailRestore();
        await bed.DisposeAsync();
        bed = await ImportTestBed.CreateAsync(configure: services => services
            .AddSingleton<IFileTrash>(trash)
            .AddSingleton<IPipelineBehavior<RestoreExcludedItemsCommand, RestoreExcludedItemsResult>>(fail));
        var items = await AddCopiesAsync(2, hash: 7);
        var resolved = await ResolveAsync(await SingleGroupAsync(), items[0], DuplicateResolutionOptions.Default);
        fail.Active = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => bed.Sender.Send(new UndoDuplicateResolutionCommand(resolved.ResolutionId!.Value), Token));

        var entry = (await bed.Library.DuplicateResolutions.GetAsync(resolved.ResolutionId!.Value, Token))!;
        Assert.Null(entry.Resolution.UndoneAt);
        fail.Active = false;
        var retry = await bed.Sender.Send(new UndoDuplicateResolutionCommand(resolved.ResolutionId!.Value), Token);
        Assert.Equal(UndoDuplicateResolutionStatus.Undone, retry.Status);
    }

    [Fact]
    public async Task Bulk_AMemberJoinedSinceThePlan_TheGroupIsSkipped_AndNothingIsRemoved()
    {
        var items = await AddCopiesAsync(2, hash: 7);
        var plan = await bed.Sender.Send(new GetBulkResolutionPlanQuery(), Token);
        var extra = await AddCopiesAsync(1, hash: 7, first: 20);

        var result = await bed.Sender.Send(new ResolveExactGroupsCommand(plan.Groups, new DuplicateResolutionOptions(MoveToTrash: true)), Token);

        Assert.Equal(0, result.ResolvedGroups);
        Assert.Equal(1, result.SkippedGroups);
        Assert.Empty(trash.Calls);
        var summaries = await bed.Library.Items.GetSummariesByIdsAsync([.. items.Concat(extra).Select(item => item.Id)], Token);
        Assert.All(summaries, summary => Assert.NotEqual(MediaItemStatus.Excluded, summary.Status));
    }

    [Fact]
    public async Task BulkPlan_LeavesOutAGroupWithNoMemberToKeep_AndWritesNothing()
    {
        var items = await AddCopiesAsync(2, hash: 7);
        await AddCopiesAsync(2, hash: 8, first: 10);
        foreach (var item in items)
        {
            item.ChangeStatus(MediaItemStatus.Missing, DateTimeOffset.UtcNow);
            await bed.Library.Items.UpdateAsync(item, Token);
        }

        var plan = await bed.Sender.Send(new GetBulkResolutionPlanQuery(), Token);

        Assert.Single(plan.Groups);
        Assert.Equal(1, plan.SkippedGroups);
        Assert.Equal(0, await bed.Library.DuplicateResolutions.CountAsync(Token));
    }

    private async Task<MediaItemStatus> StatusAsync(MediaItem item) =>
        (await bed.Library.Items.GetSummariesByIdsAsync([item.Id], Token)).Single().Status;

    private async Task<IReadOnlyList<string>> UserTagsAsync(MediaItem item) =>
        [.. (await bed.Library.Metadata.GetManyAsync([item.Id], Token))[item.Id].Tags.Where(tag => tag.Source == MetadataSource.User).Select(tag => tag.Tag.Value)];

    private async Task<HashSet<Id<Collection>>> CollectionsOfAsync(MediaItem item) =>
        [.. (await bed.Library.Collections.GetMembershipsAsync([item.Id], Token)).Select(membership => membership.CollectionId)];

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

    private sealed class FailRestore : IPipelineBehavior<RestoreExcludedItemsCommand, RestoreExcludedItemsResult>
    {
        public bool Active { get; set; }

        public Task<RestoreExcludedItemsResult> Handle(RestoreExcludedItemsCommand request, RequestHandlerDelegate<RestoreExcludedItemsResult> next, CancellationToken cancellationToken) =>
            Active ? throw new InvalidOperationException("disk error") : next();
    }

    // Runs after the merge, before the resolution is logged: a way to change the group in between.
    private sealed class AfterMerge : IPipelineBehavior<MergeMetadataCommand, MergeMetadataResult>
    {
        public Func<Task>? Then { get; set; }

        public async Task<MergeMetadataResult> Handle(MergeMetadataCommand request, RequestHandlerDelegate<MergeMetadataResult> next, CancellationToken cancellationToken)
        {
            var result = await next();
            if (Then is { } then)
            {
                await then();
            }

            return result;
        }
    }
}
