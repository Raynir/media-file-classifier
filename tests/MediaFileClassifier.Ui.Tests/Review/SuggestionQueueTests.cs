using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Analysis;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels.Review;
using MediaFileClassifier.UseCases.Browsing.ItemDetails;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Review.CompareRuns;
using MediaFileClassifier.UseCases.Review.GetSuggestionQueue;
using MediaFileClassifier.UseCases.Review.ResolveSuggestions;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Review;

/// <summary>
/// Tests for the New suggestions queue in <see cref="RunComparisonViewModel"/> (E08-S06-T04, DNEW-B6): "Suggestions ·
/// n of N", ‹ and Skip, Apply moving on once the item leaves the queue, and the header's bulk actions with their
/// confirmation, progress and Stop.
/// </summary>
public sealed class SuggestionQueueTests
{
    [Fact]
    public async Task Queue_ShowsNOfN_SkipAndPreviousStep_AndApplyMovesOnOnceTheItemLeaves()
    {
        var items = new Items();
        var first = items.AddChanged("Beach", "Beach day");
        var second = items.AddChanged("Dog", "Dog park");
        var third = items.AddChanged("Cat", "Cat nap");
        var closed = 0;
        var model = await items.OpenAsync(() => closed++);

        Assert.True(model.IsQueue);
        Assert.Equal("Suggestions · 1 of 3", model.QueueText);
        Assert.Equal(first, model.ItemId);
        Assert.False(model.PreviousItemCommand.CanExecute(null));

        await model.SkipCommand.ExecuteAsync(null);
        Assert.Equal(second, model.ItemId);
        Assert.Equal("Suggestions · 2 of 3", model.QueueText);
        await model.PreviousItemCommand.ExecuteAsync(null);
        Assert.Equal(first, model.ItemId);

        // Applying the first item's only choice settles it: it leaves the queue and the next one takes its place.
        Assert.Single(model.ChangedRows).Choose(FieldResolution.AcceptNew);
        await model.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(second, model.ItemId);
        Assert.Equal("Suggestions · 1 of 2", model.QueueText);
        Assert.Equal(0, closed);

        // At the last item Skip is disabled; settling it leaves the one before.
        await model.SkipCommand.ExecuteAsync(null);
        Assert.Equal(third, model.ItemId);
        Assert.False(model.SkipCommand.CanExecute(null));
        Assert.Single(model.ChangedRows).Choose(FieldResolution.AcceptNew);
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(second, model.ItemId);
        Assert.Equal("Suggestions · 1 of 1", model.QueueText);
    }

    [Fact]
    public async Task Queue_SettlingTheLastItem_SaysNothingIsLeft()
    {
        var items = new Items();
        items.AddChanged("Beach", "Beach day");
        var model = await items.OpenAsync();

        Assert.Single(model.ChangedRows).Choose(FieldResolution.AcceptNew);
        await model.ApplyCommand.ExecuteAsync(null);

        Assert.Null(model.ItemId);
        Assert.False(model.HasQueueItems);
        Assert.Equal("Every AI suggestion has been decided.", model.Message);
        Assert.True(model.IsQueueEmpty);
        Assert.False(model.ShowsMessage);
        Assert.False(model.ShowsQueueBar);
        Assert.False(model.AcceptAllSuggestionsCommand.CanExecute(null));
    }

    [Fact]
    public async Task Skip_WithChoicesNotApplied_AsksFirst_AndStayKeepsTheItem()
    {
        var items = new Items();
        var first = items.AddChanged("Beach", "Beach day");
        items.AddChanged("Dog", "Dog park");
        var asked = 0;
        items.Guard.Ask = _ =>
        {
            asked++;
            return Task.FromResult(UnsavedChangesChoice.Stay);
        };
        var model = await items.OpenAsync();
        Assert.Single(model.ChangedRows).Choose(FieldResolution.AcceptNew);

        await model.SkipCommand.ExecuteAsync(null);

        Assert.Equal(1, asked);
        Assert.Equal(first, model.ItemId);
        Assert.True(model.HasPendingChoices);
    }

    [Theory]
    [InlineData(SuggestionBulkAction.AcceptAll, "Apply the new AI results to 3 items?\nFields you edited or accepted get the new value too.", "Accept 3")]
    [InlineData(SuggestionBulkAction.DismissAll, "Keep the current values of 3 items? The suggestions are dismissed.", "Keep current 3")]
    [InlineData(SuggestionBulkAction.ApproveStaged, "Approve the staged results of 1 item?\nTheir new values are applied; fields you edited or accepted get them as suggestions.", "Approve 1")]
    [InlineData(SuggestionBulkAction.DiscardStaged, "Discard the staged results of 1 item? Nothing changes.", "Discard 1")]
    public async Task BulkAction_ConfirmsWithTheItemCount_SendsOneCommand_AndReloadsTheQueue(SuggestionBulkAction action, string message, string confirm)
    {
        var items = new Items();
        items.AddChanged("Beach", "Beach day");
        items.AddChanged("Dog", "Dog park");
        var staged = items.AddStaged("Cat", "Cat nap");
        var model = await items.OpenAsync();
        Assert.True(model.HasStagedItems);

        await Command(model, action).ExecuteAsync(null);

        // The two-line messages come from Strings.resx, whose line ending follows the checkout.
        var asked = Assert.Single(items.Dialogs.Asked);
        Assert.Equal((message, confirm), (asked.Message.ReplaceLineEndings("\n"), asked.Confirm));
        var sent = Assert.Single(items.Bulk);
        Assert.Equal(action, sent.Action);
        Assert.Equal(action is SuggestionBulkAction.ApproveStaged or SuggestionBulkAction.DiscardStaged ? [staged] : items.Order, sent.ItemIds);
        Assert.Null(sent.Progress);
        Assert.Equal(items.Pending.Count, model.QueueCount);
        Assert.Null(model.BulkMessage);
    }

    [Fact]
    public async Task BulkAction_Cancelled_SendsNothing()
    {
        var items = new Items();
        items.AddChanged("Beach", "Beach day");
        items.Dialogs.Answer = false;
        var model = await items.OpenAsync();

        await model.DismissAllSuggestionsCommand.ExecuteAsync(null);

        Assert.Single(items.Dialogs.Asked);
        Assert.Empty(items.Bulk);
        Assert.Equal(1, model.QueueCount);
    }

    [Fact]
    public async Task StagedBulkActions_AreOfferedOnlyWithStagedItems()
    {
        var items = new Items();
        items.AddChanged("Beach", "Beach day");
        var model = await items.OpenAsync();

        Assert.False(model.HasStagedItems);
        Assert.False(model.ApproveAllStagedCommand.CanExecute(null));
        Assert.False(model.DiscardAllStagedCommand.CanExecute(null));
        Assert.True(model.AcceptAllSuggestionsCommand.CanExecute(null));
    }

    [Fact]
    public async Task LargeBulkAction_ShowsProgress_AndStopEndsIt_SayingWhatStays()
    {
        var items = new Items { HoldBulk = true };
        for (var i = 0; i <= RunComparisonViewModel.LargeBulkThreshold; i++)
        {
            items.AddChanged("Beach", "Beach day");
        }

        var model = await items.OpenAsync();

        var running = model.AcceptAllSuggestionsCommand.ExecuteAsync(null);
        Assert.True(model.IsBulkRunning);
        Assert.Equal("Applying 0 of 501 items…", model.BulkProgressText);
        Assert.NotNull(Assert.Single(items.Bulk).Progress);
        Assert.False(model.DismissAllSuggestionsCommand.CanExecute(null));

        model.StopBulkCommand.Execute(null);
        await running;

        Assert.False(model.IsBulkRunning);
        Assert.Null(model.BulkProgressText);
        Assert.Equal("Stopped. The items done so far keep their changes.", model.BulkMessage);
    }

    [Fact]
    public async Task LeavingDuringABulkAction_AsksToStopIt_StayKeepsItRunning_StopAndLeaveStopsIt()
    {
        var items = new Items { HoldBulk = true };
        items.AddChanged("Beach", "Beach day");
        var model = await items.OpenAsync();
        var running = model.AcceptAllSuggestionsCommand.ExecuteAsync(null);
        items.Dialogs.Asked.Clear();

        items.Dialogs.Answer = false;
        Assert.False(await model.ConfirmLeaveAsync());
        Assert.True(model.IsBulkRunning);
        Assert.Equal(("A bulk action is running. Stop it and leave? The items done so far keep their changes.", "Stop and leave"), Assert.Single(items.Dialogs.Asked));

        items.Dialogs.Answer = true;
        Assert.True(await model.ConfirmLeaveAsync());
        await running;
        Assert.False(model.IsBulkRunning);
        Assert.Equal("Stopped. The items done so far keep their changes.", model.BulkMessage);
    }

    [Fact]
    public async Task ClosingThePageDuringABulkAction_StopsIt_AndSaysSo()
    {
        var items = new Items { HoldBulk = true };
        items.AddChanged("Beach", "Beach day");
        var model = await items.OpenAsync();
        var running = model.AcceptAllSuggestionsCommand.ExecuteAsync(null);

        model.Dispose();
        await running;

        var notification = Assert.Single(items.Notifications.Raised);
        Assert.Equal(("The bulk action on new suggestions stopped. The items done so far keep their changes.", NotificationSeverity.Warning), (notification.Message, notification.Severity));
    }

    [Fact]
    public async Task BulkAction_WithChoicesNotApplied_IsConfirmedBeforeTheyAreAskedAbout()
    {
        var items = new Items();
        items.AddChanged("Beach", "Beach day");
        var asked = 0;
        items.Guard.Ask = _ =>
        {
            asked++;
            return Task.FromResult(UnsavedChangesChoice.Discard);
        };
        var model = await items.OpenAsync();
        Assert.Single(model.ChangedRows).Choose(FieldResolution.AcceptNew);

        items.Dialogs.Answer = false;
        await model.AcceptAllSuggestionsCommand.ExecuteAsync(null);

        Assert.Equal(0, asked);
        Assert.True(model.HasPendingChoices);
        Assert.Empty(items.Bulk);
    }

    [Fact]
    public async Task RefreshQueue_ReadsNewItems_AndStaysOnTheItemShown()
    {
        var items = new Items();
        var first = items.AddChanged("Beach", "Beach day");
        var model = await items.OpenAsync();
        items.AddChanged("Dog", "Dog park");

        await model.RefreshQueueAsync();

        Assert.Equal((2, first), (model.QueueCount, model.ItemId));
    }

    [Fact]
    public async Task BrowserPages_ShowNewSuggestions_OpensTheQueueInTheBrowsersPlace_AndClosingBringsTheBrowserBack()
    {
        await using var app = TestServices.Build(fullStack: true);
        var regions = app.Services.GetRequiredService<ShellRegions>();
        var pages = app.Services.GetRequiredService<BrowserPages>();

        pages.ShowNewSuggestions();

        var queue = Assert.IsType<RunComparisonViewModel>(regions.Browser);
        Assert.True(queue.IsQueue);
        await queue.Loading;
        Assert.Equal("Every AI suggestion has been decided.", queue.Message);

        // Opening it again keeps the open queue.
        pages.ShowNewSuggestions();
        Assert.Same(queue, regions.Browser);

        // Nothing was shown before, so the browser comes.
        await queue.CloseCommand.ExecuteAsync(null);
        Assert.IsType<ViewModels.Browser.ThumbnailGridViewModel>(regions.Browser);
    }

    private static CommunityToolkit.Mvvm.Input.IAsyncRelayCommand Command(RunComparisonViewModel model, SuggestionBulkAction action) => action switch
    {
        SuggestionBulkAction.AcceptAll => model.AcceptAllSuggestionsCommand,
        SuggestionBulkAction.DismissAll => model.DismissAllSuggestionsCommand,
        SuggestionBulkAction.ApproveStaged => model.ApproveAllStagedCommand,
        _ => model.DiscardAllStagedCommand,
    };

    /// <summary>
    /// Items with a describer run each and a newer one, applied or staged; an item leaves the queue once an edit for it
    /// is written. Answers the queue, comparison and details queries and records the bulk commands.
    /// </summary>
    private sealed class Items : FakeSender
    {
        private readonly ModelRegistration model = ModelRegistration.Create("onnx", "llava", "1.6", null, null, DateTimeOffset.UnixEpoch);
        private readonly Dictionary<Id<MediaItem>, ItemMetadata> metadata = [];
        private DateTimeOffset now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

        public List<Id<MediaItem>> Order { get; } = [];

        public HashSet<Id<MediaItem>> Pending { get; } = [];

        public List<ResolveSuggestionsCommand> Bulk { get; } = [];

        public FakeDialogs Dialogs { get; } = new();

        public FakeNotifications Notifications { get; } = new();

        public UnsavedChangesGuard Guard { get; } = new(TestLocalizer.EnUs());

        public bool HoldBulk { get; init; }

        public Id<MediaItem> AddChanged(string previous, string next) => Add(previous, next, stage: false);

        public Id<MediaItem> AddStaged(string previous, string next) => Add(previous, next, stage: true);

        public async Task<RunComparisonViewModel> OpenAsync(Action? close = null)
        {
            var comparison = new RunComparisonViewModel(this, TestLocalizer.EnUs(), guard: Guard, dialogs: Dialogs, notifications: Notifications);
            await comparison.OpenQueueAsync(close ?? (() => { }));
            return comparison;
        }

        public override Task<TResponse> Send<TResponse>(MediatR.IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is ResolveSuggestionsCommand bulk)
            {
                Bulk.Add(bulk);
                if (HoldBulk)
                {
                    return (Task<TResponse>)(object)HoldAsync(cancellationToken);
                }

                Pending.ExceptWith(bulk.ItemIds);
                return Task.FromResult((TResponse)(object)new EditMetadataResult([.. bulk.ItemIds]));
            }

            return base.Send(request, cancellationToken);
        }

        protected override object? Handle(object request) => request switch
        {
            GetSuggestionQueueQuery => new SuggestionQueue(
                [.. Order.Where(Pending.Contains)],
                [.. Order.Where(id => Pending.Contains(id) && metadata[id].HasStagedRun)]),
            GetRunComparisonQuery query => metadata[query.ItemId].CompareRuns() is { } comparison
                ? new RunComparisonView(query.ItemId, comparison, new Dictionary<Id<ModelRegistration>, string> { [model.Id] = "llava" }, RetainedPreviousRuns: 3)
                : null,
            GetItemDetailsQuery => null,
            EditMetadataCommand command => Edit(command),
            _ => base.Handle(request),
        };

        private static async Task<EditMetadataResult> HoldAsync(CancellationToken cancellationToken)
        {
            await TestWait.NeverAsync(cancellationToken);
            return new EditMetadataResult([]);
        }

        private Id<MediaItem> Add(string previous, string next, bool stage)
        {
            var id = Id<MediaItem>.New();
            var item = new ItemMetadata(id);
            var first = Run(id);
            item.ApplyRun(first, [AiFieldValue.For(first, DescriptiveField.Title, FieldValue.FromText(previous), null, now)], [], 1);
            var second = Run(id);
            var values = new[] { AiFieldValue.For(second, DescriptiveField.Title, FieldValue.FromText(next), null, now) };
            if (stage)
            {
                item.StageRun(second, values, []);
            }
            else
            {
                item.ApplyRun(second, values, [], 1);
            }

            metadata[id] = item;
            Order.Add(id);
            Pending.Add(id);
            return id;
        }

        private AnalysisRun Run(Id<MediaItem> id)
        {
            now = now.AddDays(1);
            var run = AnalysisRun.Start(id, AnalyzerKeys.Describer, model, "v1", now);
            run.Complete(now);
            return run;
        }

        private EditMetadataResult Edit(EditMetadataCommand command)
        {
            now = now.AddDays(1);
            foreach (var id in command.ItemIds)
            {
                foreach (var edit in command.Edits)
                {
                    switch (edit)
                    {
                        case MetadataEdit.AcceptRunValue value:
                            metadata[id].AcceptRunValue(value.Field, value.RunId, now);
                            break;
                        case MetadataEdit.ResolveStagedRun resolve:
                            metadata[id].ResolveStagedRun(resolve.RunId, resolve.Decision, resolve.RetainedPreviousRuns, now);
                            break;
                        default:
                            throw new NotSupportedException(edit.GetType().Name);
                    }
                }

                Pending.Remove(id);
            }

            return new EditMetadataResult([.. command.ItemIds]);
        }
    }

    private sealed class FakeNotifications : INotificationService
    {
        public List<Notification> Raised { get; } = [];

        public void Notify(Notification notification) => Raised.Add(notification);
    }

    private sealed class FakeDialogs : IAnalysisDialogs
    {
        public List<(string Message, string Confirm)> Asked { get; } = [];

        public bool Answer { get; set; } = true;

        public Task<bool> ConfirmAsync(string message, string confirmLabel, string cancelLabel)
        {
            Asked.Add((message, confirmLabel));
            return Task.FromResult(Answer);
        }

        public Task<(bool Confirmed, bool Staged)> ConfirmStageableAsync(string message, string confirmLabel, string cancelLabel) =>
            Task.FromResult((Answer, false));

        public Task<LongVideoAnswer> ConfirmLongVideosAsync(LongVideoPrompt prompt) => throw new NotSupportedException();

        public Task ShowAsync(string message) => Task.CompletedTask;
    }
}
