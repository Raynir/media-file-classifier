using Avalonia.Controls;
using Avalonia.Threading;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Tags;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Search.Query;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediaFileClassifier.UseCases.Tags.Operations;
using MediaFileClassifier.UseCases.Tags.ResumeTagOperation;
using MediaFileClassifier.UseCases.Tags.StartTagOperation;
using MediaFileClassifier.UseCases.Tags.StopTagOperation;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Tags;

public class TagOperationsTests
{
    private static TagOperationBed Bed() => new(
        TagsTestBed.Tag("dog", 10, ai: 10), TagsTestBed.Tag("puppy", 4, ai: 3, user: 1), TagsTestBed.Tag("sofa", 1, user: 1));

    [Fact]
    public Task Rename_SendsTheNewName_AndBecomesAMergeForAnExistingOne() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        await bed.ShowAsync();
        bed.Dialogs.Answer = dialog =>
        {
            var rename = (ViewModels.Tags.RenameTagDialogViewModel)dialog;
            Assert.False(rename.ConfirmCommand.CanExecute(null));
            rename.NewName = "a, b";
            Assert.Equal("A tag can't have a comma or semicolon.".Replace('\'', '’'), rename.Error);
            Assert.False(rename.ConfirmCommand.CanExecute(null));
            rename.NewName = "Puppy";
            Assert.Null(rename.ExistsText);
            Assert.True(rename.ConfirmCommand.CanExecute(null));
            rename.NewName = "DOG";
            Assert.Equal("“dog” already exists (10 items). The two tags will be merged.", rename.ExistsText);
            Assert.Equal("Merge", rename.ConfirmText);
            return true;
        };

        await bed.Model.RenameCommand.ExecuteAsync(bed.Row("puppy"));

        var sent = Assert.IsType<MergeTagsCommand>(Assert.Single(bed.Sender.Sent));
        Assert.Equal("dog", sent.Target);
        Assert.Equal("puppy", Assert.Single(sent.Sources).Value);
    });

    [Fact]
    public Task Merge_KeepsTheMostUsedName_OrAnotherOne() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        await bed.ShowAsync();
        bed.Sender.Usage = new(new TagCounts(4, 3, 1, 0), ["Puppies", "Pets", "A", "B"]);
        bed.Row("dog").IsTicked = true;
        bed.Row("puppy").IsTicked = true;
        ViewModels.Tags.MergeTagsDialogViewModel? merge = null;
        bed.Dialogs.Answer = dialog =>
        {
            merge = (ViewModels.Tags.MergeTagsDialogViewModel)dialog;
            return false;
        };

        await bed.Model.MergeCommand.ExecuteAsync(null);
        await merge!.Loading;

        Assert.Equal("Merge 2 tags", merge.Title);
        Assert.Equal("dog", merge.Target);
        Assert.Equal("puppy becomes dog on 4 items.", merge.SummaryText);
        Assert.Equal("Used in 4 saved searches, which won’t find it anymore: Puppies, Pets, A and 1 more", merge.SavedSearchesText);
        merge.OtherName = "hound";
        await merge.Loading;
        Assert.Equal("dog and puppy become hound on 4 items.", merge.SummaryText);
        merge.OtherName = string.Empty;
        Assert.False(merge.ConfirmCommand.CanExecute(null));
        Assert.Empty(bed.Sender.Sent);
    });

    [Fact]
    public Task MergeInto_AsksForAnotherTag() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        await bed.ShowAsync();
        bed.Dialogs.Answer = dialog =>
        {
            var merge = (ViewModels.Tags.MergeTagsDialogViewModel)dialog;
            Assert.True(merge.IsInto);
            merge.OtherName = "SOFA";
            Assert.False(merge.ConfirmCommand.CanExecute(null));
            merge.OtherName = "dog";
            return true;
        };

        await bed.Model.MergeIntoCommand.ExecuteAsync(bed.Row("sofa"));

        Assert.Equal("dog", Assert.IsType<MergeTagsCommand>(Assert.Single(bed.Sender.Sent)).Target);
    });

    [Theory]
    [InlineData(2, 1, true)]
    [InlineData(0, 3, false)]
    public Task Delete_TicksTheBlockOnlyForAiOrFileTags(int fromAi, int fromUser, bool block) => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        await bed.ShowAsync();
        bed.Sender.Usage = new(new TagCounts(3, fromAi, fromUser, 0), []);

        await bed.Model.DeleteCommand.ExecuteAsync(bed.Row("sofa"));

        var dialog = Assert.IsType<ViewModels.Tags.DeleteTagsDialogViewModel>(Assert.Single(bed.Dialogs.Shown));
        Assert.Equal("Delete “sofa”?", dialog.Title);
        Assert.Equal(fromAi > 0 ? "It’s removed from 3 items: 2 from AI, 1 of yours." : "It’s removed from 3 items: 3 of yours.", dialog.BodyText);
        Assert.Equal(block, Assert.IsType<DeleteTagsCommand>(Assert.Single(bed.Sender.Sent)).Block);
    });

    [Fact]
    public Task ARefusedStart_IsToldAndKeepsTheTicks() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        await bed.ShowAsync();
        bed.Sender.Outcome = TagOperationOutcome.ImportRunning;
        bed.Row("sofa").IsTicked = true;

        await bed.Model.DeleteCommand.ExecuteAsync(null);

        Assert.Equal("Tags can’t be changed while an import runs.", Assert.Single(bed.Notifications.Shown).Message);
        Assert.True(bed.Model.HasSelection);
    });

    [Fact]
    public Task AnImport_DisablesTheActions() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        bed.ImportRuns = true;
        await bed.ShowAsync();
        bed.Row("sofa").IsTicked = true;

        Assert.True(bed.Model.IsImportRunning);
        Assert.False(bed.Model.DeleteCommand.CanExecute(null));
        Assert.False(bed.Model.RenameCommand.CanExecute(bed.Row("dog")));
        Assert.True(bed.Find<TextBlock>("ImportNotice").IsEffectivelyVisible);
    });

    [Fact]
    public Task WhileAnOperationRuns_TheBarShowsProgressAndStops_AndItsTagsAreDisabled() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        await bed.ShowAsync();
        var running = TagOperationBed.Operation(MetadataOperationKind.TagMerge, TagOperationState.Running, "dog", "puppy");
        var waiting = TagOperationBed.Operation(MetadataOperationKind.TagDelete, TagOperationState.New, null, "sofa") with { Waiting = TagOperationAction.Run };
        bed.Sender.Operations.AddRange([waiting, running]);

        await Task.Run(() => bed.Report(running, 19, 50));
        await TestWait.UntilAsync(() => bed.Model.IsOperationRunning, () => "the running bar");
        await bed.Monitor.Loading;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Merging puppy into dog…", bed.Model.OperationText);
        Assert.Equal("19 of 50 items", bed.Model.OperationProgressText);
        Assert.Equal("Merging puppy into dog, 38 percent", bed.Model.OperationName);
        Assert.Equal("+1 waiting", bed.Model.OperationWaitingText);
        Assert.True(bed.Row("puppy").IsBusy);
        Assert.False(bed.Model.DeleteCommand.CanExecute(bed.Row("sofa")));
        Assert.True(bed.Find<Border>("OperationBar").IsEffectivelyVisible);

        await bed.Model.StopOperationCommand.ExecuteAsync(null);
        Assert.Equal(running.OperationId, Assert.IsType<StopTagOperationCommand>(Assert.Single(bed.Sender.Sent)).OperationId);

        bed.Sender.Operations.Clear();
        bed.Sender.Operations.Add(running with { State = TagOperationState.Stopped });
        await bed.RefreshAsync();
        Assert.False(bed.Model.IsOperationRunning);
        Assert.False(bed.Row("puppy").IsBusy);
        Assert.Empty(bed.Notifications.Shown);
    });

    [Fact]
    public Task AFinishedOperation_IsToldOnce_AndItsUndoAsksOnlyWhenItemsChanged() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        await bed.ShowAsync();
        var operation = TagOperationBed.Operation(MetadataOperationKind.TagMerge, TagOperationState.Running, "dog", "puppy");
        bed.Sender.Operations.Add(operation);
        await bed.RefreshAsync();

        bed.Sender.Operations[0] = operation with { State = TagOperationState.Completed, ChangedItems = 4 };
        await bed.RefreshAsync();
        await bed.RefreshAsync();

        var toast = Assert.Single(bed.Notifications.Shown);
        Assert.Equal("puppy was merged into dog on 4 items.", toast.Message);
        await toast.Action!.Run!();
        Assert.Empty(bed.Dialogs.Shown);
        Assert.IsType<UndoTagOperationCommand>(Assert.Single(bed.Sender.Sent));

        bed.Sender.Undo = new(3, 1, 0);
        bed.Dialogs.Answer = _ => false;
        await toast.Action.Run!();
        var question = Assert.IsType<ViewModels.Tags.UndoTagDialogViewModel>(Assert.Single(bed.Dialogs.Shown));
        Assert.Equal("Undo “puppy → dog”?", question.Title);
        Assert.Equal("1 item changed since and keeps its tags.", question.SkippedText);
        Assert.Single(bed.Sender.Sent);
    });

    [Fact]
    public Task AFailedOperation_OffersTryAgainAndUndo() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        await bed.ShowAsync();
        var operation = TagOperationBed.Operation(MetadataOperationKind.TagDelete, TagOperationState.Running, null, "puppy");
        bed.Sender.Operations.Add(operation);
        await bed.RefreshAsync();

        bed.Sender.Operations[0] = operation with { State = TagOperationState.Failed, ChangedItems = 2, TotalItems = 4 };
        await bed.RefreshAsync();

        var toast = Assert.Single(bed.Notifications.Shown);
        Assert.Equal(NotificationSeverity.Error, toast.Severity);
        Assert.Equal("Couldn’t finish: 2 of 4 items were changed.", toast.Message);
        Assert.Equal("Undo", toast.SecondAction!.Label);
        await toast.Action!.Run!();
        Assert.IsType<ContinueTagOperationCommand>(Assert.Single(bed.Sender.Sent));
    });

    [Fact]
    public async Task ShowItems_WithTheAppsServices_LeavesTheTagsPageForTheFilteredItems()
    {
        await using var app = TestServices.Build(fullStack: true);
        await TestApp.RunAsync(() =>
        {
            var pages = app.Services.GetRequiredService<BrowserPages>();
            pages.ShowDuplicates();
            pages.ShowTags();
            Dispatcher.UIThread.RunJobs();
            Assert.True(pages.IsTagsShown);
            Assert.False(pages.IsDuplicatesShown);

            app.Services.GetRequiredService<ITagItemsNavigator>().ShowItems(TagName.From("dog"));
            Dispatcher.UIThread.RunJobs();

            Assert.False(pages.IsTagsShown);
            var filters = app.Services.GetRequiredService<SearchResultSource>().Filters;
            var tags = Assert.IsType<IncludeExcludeValue>(filters.Get(QueryFilterIds.Tags));
            Assert.Equal(["dog"], tags.Include);
        });
    }

    [Fact]
    public async Task AToastsSecondButton_RunsItsOwnAction()
    {
        var ran = new List<string>();
        var notification = new Notification("Failed", NotificationSeverity.Error, new NotificationAction("Try again", () => Task.CompletedTask))
        {
            SecondAction = new NotificationAction("Undo", () => Task.CompletedTask),
        };
        using var toast = new ToastViewModel(notification, new ManualClock(), run => run(), _ => { }, chosen =>
        {
            ran.Add(chosen.ChosenAction!.Label);
            return Task.CompletedTask;
        });

        Assert.True(toast.HasSecondAction);
        await toast.RunSecondActionCommand.ExecuteAsync(null);

        Assert.Equal(["Undo"], ran);
    }

    [Fact]
    public Task ADialogThatCantReadTheUsage_SaysSo() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        await bed.ShowAsync();
        bed.Sender.UsageError = new InvalidOperationException("busy");

        await bed.Model.RenameCommand.ExecuteAsync(bed.Row("puppy"));

        Assert.Empty(bed.Dialogs.Shown);
        Assert.Equal(NotificationSeverity.Warning, Assert.Single(bed.Notifications.Shown).Severity);
    });

    [Fact]
    public Task AMergeDialogThatCantReadTheUsage_StillOpens_WithoutASummary() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        await bed.ShowAsync();
        bed.Sender.UsageError = new InvalidOperationException("busy");
        bed.Row("dog").IsTicked = true;
        bed.Row("puppy").IsTicked = true;
        ViewModels.Tags.MergeTagsDialogViewModel? merge = null;
        bed.Dialogs.Answer = dialog =>
        {
            merge = (ViewModels.Tags.MergeTagsDialogViewModel)dialog;
            return false;
        };

        await bed.Model.MergeCommand.ExecuteAsync(null);
        await merge!.Loading;

        Assert.Null(merge.SummaryText);
    });

    [Fact]
    public Task AnImportThatEndsWhileItIsChecked_IsNotMissed() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        await bed.ShowAsync();
        await bed.Model.ImportCheck;
        bed.ImportRuns = true;
        var gate = bed.JobsGate = new TaskCompletionSource();
        var reads = bed.JobReads;
        bed.RaiseJobsChanged();
        await TestWait.UntilAsync(() => bed.JobReads > reads, () => "the jobs are read");

        bed.ImportRuns = false;
        bed.RaiseJobsChanged();
        Dispatcher.UIThread.RunJobs();
        bed.JobsGate = null;
        gate.SetResult();
        await bed.Model.ImportCheck;

        Assert.False(bed.Model.IsImportRunning);
    });

    [Fact]
    public Task AFailedRead_DoesNotDropTheChangeThatCameDuringIt() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        await bed.ShowAsync();
        using var release = new ManualResetEventSlim();
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        bed.Sender.ReadingOperations = () =>
        {
            if (Interlocked.Increment(ref reads) == 1)
            {
                reading.SetResult();
                release.Wait(TimeSpan.FromSeconds(30));
                throw new InvalidOperationException("busy");
            }
        };

        var first = bed.Monitor.RefreshAsync();
        await reading.Task;
        bed.Sender.Operations.Add(TagOperationBed.Operation(MetadataOperationKind.TagRename, TagOperationState.Running, "hound", "dog"));
        var second = bed.Monitor.RefreshAsync();
        release.Set();
        await first;
        await second;

        Assert.NotNull(bed.Monitor.Running);
        Assert.False(bed.Monitor.HasFailed);
    });

    [Fact]
    public Task AnotherLibrary_DropsTheRunningChange_AndItsToastButtonsDoNothing() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        await bed.ShowAsync();
        var running = TagOperationBed.Operation(MetadataOperationKind.TagRename, TagOperationState.Running, "hound", "dog");
        bed.Sender.Operations.Add(running);
        await bed.RefreshAsync();
        bed.Sender.Operations.Clear();
        bed.Sender.Operations.Add(running with { State = TagOperationState.Completed, ChangedAt = DateTimeOffset.UnixEpoch.AddMinutes(1) });
        await bed.RefreshAsync();
        var toast = Assert.Single(bed.Notifications.Shown);
        bed.Sender.Operations.Clear();
        bed.Sender.Operations.Add(running);
        await bed.RefreshAsync();
        Assert.NotNull(bed.Monitor.Running);

        bed.Sender.Operations.Clear();
        await bed.Session.SetCurrentAsync(null);
        Dispatcher.UIThread.RunJobs();
        await toast.Action!.Run!();
        await toast.SecondAction!.Run!();

        Assert.Null(bed.Monitor.Running);
        Assert.Empty(bed.Sender.Sent);
        Assert.Equal(0, bed.Navigator.ChangesShown);
    });
}
