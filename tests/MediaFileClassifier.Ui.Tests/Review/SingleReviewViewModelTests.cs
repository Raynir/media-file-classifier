#pragma warning disable RS0030 // perf-loop pacing, MFC-1128 left waits
using Avalonia.Threading;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Previews;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.ViewModels.Review;
using MediaFileClassifier.UseCases.Browsing.ItemDetails;
using MediaFileClassifier.UseCases.Review.GetReviewProgress;
using MediaFileClassifier.UseCases.Review.GetReviewQueuePage;
using MediaFileClassifier.UseCases.Review.ReanalyzeItems;
using MediaFileClassifier.UseCases.Review.SkipReviewItem;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Review;

/// <summary>
/// Tests for <see cref="SingleReviewViewModel"/> (E08-S02-T01, T03, T04) against a real library in a temporary folder:
/// the walk through the queue with Accept, Reject, Skip, Edit and Previous, the end-of-queue screen, an item that was
/// removed, the unsaved-changes guard and the preloaded window.
/// </summary>
public sealed class SingleReviewViewModelTests : IAsyncDisposable
{
    // The full stack: a review write publishes a metadata change, and its handler refreshes the grid, which needs the
    // job system (MFC-1141).
    private readonly TestServices app = TestServices.Build(fullStack: true, configure: AddMissingFileDecoder);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IOpenLibrary Library => app.Services.GetRequiredService<ILibrarySession>().Current!;

    [Fact]
    public Task Open_ShowsTheFirstItemOfTheQueue_WithItsPositionAndProgress() => TestApp.RunAsync(async () =>
    {
        var items = await CreateLibraryAsync(3);
        var review = NewReview();

        await review.OpenAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst, () => { });

        Assert.Equal(items[0].Id, review.Item?.Id);
        Assert.True(review.IsActive);
        Assert.False(review.IsLoading);
        Assert.Equal(1, review.Number);
        Assert.Equal(items[0].Id, review.Editor.ItemId);
        await TestWait.UntilAsync(() => review.Progress is { Pending: 3 }, () => "review.Progress is { Pending: 3 }");
        Assert.Contains("of 3", review.PositionText, StringComparison.Ordinal);
        Assert.True(review.AcceptCommand.CanExecute(null));
        Assert.False(review.PreviousCommand.CanExecute(null));
    });

    [Fact]
    public Task Accept_WritesTheReviewState_MovesToTheNextItem_AndKeepsTheProgressInStep() => TestApp.RunAsync(async () =>
    {
        var items = await CreateLibraryAsync(3);
        var review = await OpenAsync();

        await review.AcceptCommand.ExecuteAsync(null);

        Assert.Equal(items[1].Id, review.Item?.Id);
        Assert.Equal(1, review.SessionReviewed);
        Assert.Equal(new ReviewProgress(1, 2), review.Progress);
        Assert.NotNull(review.UndoText);
        Assert.Equal(ReviewOutcome.Accepted, (await Library.Items.GetAsync(items[0].Id, Token))?.ReviewOutcome);
    });

    [Fact]
    public Task Accept_PressedTwiceAtOnce_ReviewsOnlyTheShownItem_AndDoesNotSkipTheNextOne() => TestApp.RunAsync(async () =>
    {
        var items = await CreateLibraryAsync(3);
        var review = await OpenAsync();

        var first = review.AcceptCommand.ExecuteAsync(null);
        var second = review.AcceptCommand.ExecuteAsync(null);
        await Task.WhenAll(first, second);

        Assert.Equal(items[1].Id, review.Item?.Id);
        Assert.Equal(1, review.SessionReviewed);
        Assert.Equal(ReviewStatus.Unreviewed, (await Library.Items.GetAsync(items[1].Id, Token))?.ReviewStatus);
    });

    [Fact]
    public Task Leave_WhileAStepIsRunning_DoesNotLetTheStepShowTheEndScreen() => TestApp.RunAsync(async () =>
    {
        await CreateLibraryAsync(2);
        var sender = new GatedSkipSender(app.Services.GetRequiredService<ISender>());
        var review = new SingleReviewViewModel(sender, app.Services.GetRequiredService<PreviewLoader>(), TestLocalizer.EnUs());
        await review.OpenAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst, () => { });
        await review.SkipCommand.ExecuteAsync(null);
        sender.Arm();

        // The second skip is held while its undo entry is written; the review is left meanwhile.
        var skipping = review.SkipCommand.ExecuteAsync(null);
        await sender.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
        review.Deactivate();
        sender.Release();
        await skipping;

        Assert.False(review.IsEnded);
        Assert.False(review.IsActive);
        Assert.Null(review.Item);
    });

    [Fact]
    public Task Undo_AfterAccept_StepsBackToTheItem_AsItWasBefore() => TestApp.RunAsync(async () =>
    {
        var items = await CreateLibraryAsync(3);
        var review = await OpenAsync();
        await review.AcceptCommand.ExecuteAsync(null);
        Assert.True(review.UndoCommand.CanExecute(null));

        await review.UndoCommand.ExecuteAsync(null);

        Assert.Equal(items[0].Id, review.Item?.Id);
        Assert.Equal(ReviewStatus.Unreviewed, (await Library.Items.GetAsync(items[0].Id, Token))?.ReviewStatus);
        Assert.Equal(0, review.SessionReviewed);
        Assert.Equal(new ReviewProgress(0, 3), review.Progress);
        Assert.Null(review.UndoText);
        Assert.False(review.UndoCommand.CanExecute(null));
        Assert.True(review.AcceptCommand.CanExecute(null));
    });

    [Fact]
    public Task Open_WaitsForTheProgress_SoAcceptAndUndoAdjustAKnownCount() => TestApp.RunAsync(async () =>
    {
        // MFC-1174: a progress read that answered after Accept and Undo put back the count from before the Undo.
        var items = await CreateLibraryAsync(3);
        var sender = new HeldProgressSender(app.Services.GetRequiredService<ISender>());
        var review = new SingleReviewViewModel(sender, app.Services.GetRequiredService<PreviewLoader>(), TestLocalizer.EnUs());
        var opening = review.OpenAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst, () => { });
        await TestWait.UntilAsync(() => sender.PageAnswered, () => "the queue page to answer while the progress read is held");
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);

        Assert.False(sender.DetailsSentWhileHeld);
        sender.Release();
        await opening;

        Assert.Equal(items[0].Id, review.Item?.Id);
        Assert.Equal(new ReviewProgress(0, 3), review.Progress);
        await review.AcceptCommand.ExecuteAsync(null);
        Assert.Equal(new ReviewProgress(1, 2), review.Progress);
        await review.UndoCommand.ExecuteAsync(null);
        Assert.Equal(new ReviewProgress(0, 3), review.Progress);
    });

    [Fact]
    public Task Undo_AfterSkip_StepsBackWithoutChangingAnything() => TestApp.RunAsync(async () =>
    {
        var items = await CreateLibraryAsync(2);
        var review = await OpenAsync();
        await review.SkipCommand.ExecuteAsync(null);

        await review.UndoCommand.ExecuteAsync(null);

        Assert.Equal(items[0].Id, review.Item?.Id);
        Assert.Null(review.UndoText);
    });

    [Fact]
    public Task Undo_OnTheEndScreen_StepsBackToTheLastItem() => TestApp.RunAsync(async () =>
    {
        var items = await CreateLibraryAsync(1);
        var review = await OpenAsync();
        await review.RejectCommand.ExecuteAsync(null);
        Assert.True(review.IsEnded);

        await review.UndoCommand.ExecuteAsync(null);

        Assert.False(review.IsEnded);
        Assert.Equal(items[0].Id, review.Item?.Id);
        Assert.Equal(ReviewStatus.Unreviewed, (await Library.Items.GetAsync(items[0].Id, Token))?.ReviewStatus);
    });

    [Fact]
    public Task Reanalyze_WhenQueued_LeavesTheItemAndMovesOn_LikeASkip() => TestApp.RunAsync(async () =>
    {
        var items = await CreateLibraryAsync(2);
        var sender = new QueuingSender(app.Services.GetRequiredService<ISender>());
        var review = new SingleReviewViewModel(sender, app.Services.GetRequiredService<PreviewLoader>(), TestLocalizer.EnUs());
        await review.OpenAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst, () => { });

        await review.ReanalyzeCommand.ExecuteAsync(null);

        Assert.Equal([items[0].Id], sender.Reanalyzed);
        Assert.Equal(items[1].Id, review.Item?.Id);
        Assert.Contains("Re-analysing", review.UndoText, StringComparison.Ordinal);
        Assert.Equal(0, review.SessionReviewed);
    });

    [Fact]
    public Task Reanalyze_WhenNothingCanBeQueued_ShowsAnErrorAndStaysOnTheItem() => TestApp.RunAsync(async () =>
    {
        // Without the job system nothing can be queued; Re-analyze writes nothing, so the grid is never refreshed.
        await using var bare = TestServices.Build(configure: AddMissingFileDecoder);
        var items = await ReviewTestLibrary.CreateAsync(bare, 2);
        var review = new SingleReviewViewModel(bare.Services.GetRequiredService<ISender>(), bare.Services.GetRequiredService<PreviewLoader>(), TestLocalizer.EnUs());
        await review.OpenAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst, () => { });

        await review.ReanalyzeCommand.ExecuteAsync(null);

        Assert.Equal(items[0].Id, review.Item?.Id);
        Assert.NotNull(review.ActionError);
    });

    [Fact]
    public Task Reject_MarksTheItemRejected_AndMovesOn() => TestApp.RunAsync(async () =>
    {
        var items = await CreateLibraryAsync(2);
        var review = await OpenAsync();

        await review.RejectCommand.ExecuteAsync(null);

        Assert.Equal(items[1].Id, review.Item?.Id);
        Assert.Equal(ReviewOutcome.Rejected, (await Library.Items.GetAsync(items[0].Id, Token))?.ReviewOutcome);
    });

    [Fact]
    public Task Skip_KeepsTheItemUnreviewed_AndMovesOn() => TestApp.RunAsync(async () =>
    {
        var items = await CreateLibraryAsync(2);
        var review = await OpenAsync();

        await review.SkipCommand.ExecuteAsync(null);

        Assert.Equal(items[1].Id, review.Item?.Id);
        Assert.Equal(0, review.SessionReviewed);
        Assert.Equal(ReviewStatus.Unreviewed, (await Library.Items.GetAsync(items[0].Id, Token))?.ReviewStatus);
    });

    [Fact]
    public Task Previous_GoesBackToTheItemJustLeft_AndForwardAgainWithoutReadingTheQueue() => TestApp.RunAsync(async () =>
    {
        var items = await CreateLibraryAsync(3);
        var review = await OpenAsync();
        await review.SkipCommand.ExecuteAsync(null);

        await review.PreviousCommand.ExecuteAsync(null);

        Assert.Equal(items[0].Id, review.Item?.Id);
        Assert.Equal(1, review.Number);
        Assert.False(review.PreviousCommand.CanExecute(null));

        await review.SkipCommand.ExecuteAsync(null);
        Assert.Equal(items[1].Id, review.Item?.Id);
    });

    [Fact]
    public Task Previous_ToAnAcceptedItem_ShowsItsReviewedLine() => TestApp.RunAsync(async () =>
    {
        await CreateLibraryAsync(2);
        var review = await OpenAsync();
        await review.AcceptCommand.ExecuteAsync(null);

        await review.PreviousCommand.ExecuteAsync(null);

        Assert.NotNull(review.ReviewedLine);
        Assert.Contains("Accepted", review.ReviewedLine, StringComparison.Ordinal);
    });

    [Fact]
    public Task Edit_SwitchesToTheEditor_AndSavingMarksTheItemEditedAndMovesOn() => TestApp.RunAsync(async () =>
    {
        var items = await CreateLibraryAsync(2);
        var review = await OpenAsync();

        review.EditCommand.Execute(null);
        Assert.True(review.IsEditing);
        Assert.False(review.AcceptCommand.CanExecute(null));
        review.Editor.Descriptive[0].Text = "Puppy";
        await review.SaveEditAsync();

        await TestWait.UntilAsync(() => review.Item?.Id == items[1].Id, () => "review.Item?.Id == items[1].Id");
        Assert.False(review.IsEditing);
        Assert.Equal(ReviewOutcome.Edited, (await Library.Items.GetAsync(items[0].Id, Token))?.ReviewOutcome);
        Assert.Equal(1, review.SessionReviewed);
    });

    [Fact]
    public Task Escape_WhileEditing_DiscardsTheEdit_AndStaysOnTheItem() => TestApp.RunAsync(async () =>
    {
        var items = await CreateLibraryAsync(2);
        var closed = false;
        var review = await OpenAsync(() => closed = true);
        review.EditCommand.Execute(null);
        review.Editor.Descriptive[0].Text = "Puppy";

        await review.EscapeAsync();

        Assert.False(review.IsEditing);
        Assert.False(review.Editor.IsDirty);
        Assert.False(closed);
        Assert.Equal(items[0].Id, review.Item?.Id);
    });

    [Fact]
    public Task Escape_NotEditing_ClosesTheReview() => TestApp.RunAsync(async () =>
    {
        await CreateLibraryAsync(1);
        var closed = false;
        var review = await OpenAsync(() => closed = true);

        await review.EscapeAsync();

        Assert.True(closed);
    });

    [Fact]
    public Task Leave_WithStagedEdits_AsksFirst_AndStaysWhenTheUserDoes() => TestApp.RunAsync(async () =>
    {
        await CreateLibraryAsync(1);
        var guard = new UnsavedChangesGuard(TestLocalizer.EnUs()) { Ask = _ => Task.FromResult(UnsavedChangesChoice.Stay) };
        var closed = false;
        var review = NewReview(guard);
        await review.OpenAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst, () => closed = true);
        review.EditCommand.Execute(null);
        review.Editor.Descriptive[0].Text = "Puppy";

        await review.LeaveAsync();

        Assert.False(closed);
        Assert.True(review.Editor.IsDirty);
    });

    [Fact]
    public Task LastItem_ShowsTheEndScreen_AndReviewSkippedStartsAgainFromTheTop() => TestApp.RunAsync(async () =>
    {
        var items = await CreateLibraryAsync(2);
        var review = await OpenAsync();
        await review.SkipCommand.ExecuteAsync(null);
        await review.AcceptCommand.ExecuteAsync(null);

        Assert.True(review.IsEnded);
        Assert.False(review.HasItem);
        await TestWait.UntilAsync(() => review.Progress is { Pending: 1 }, () => "review.Progress is { Pending: 1 }");
        Assert.True(review.CanReviewSkipped);
        Assert.False(review.IsAllCaughtUp);

        await review.ReviewSkippedCommand.ExecuteAsync(null);

        Assert.False(review.IsEnded);
        Assert.Equal(items[0].Id, review.Item?.Id);
        Assert.Equal(1, review.Number);
    });

    [Fact]
    public Task EmptyQueue_ShowsAllCaughtUp() => TestApp.RunAsync(async () =>
    {
        await CreateLibraryAsync(0);
        var review = await OpenAsync();

        Assert.True(review.IsEnded);
        Assert.True(review.IsAllCaughtUp);
        Assert.False(review.CanAct);
    });

    [Fact]
    public Task AnItemRemovedWhileWalking_IsLeftOut_AndTheNextOneShows() => TestApp.RunAsync(async () =>
    {
        var items = await CreateLibraryAsync(8);
        var review = await OpenAsync();
        await TestWait.UntilAsync(() => review.PreparedCount == 4, () => "review.PreparedCount == 4");
        await Library.Items.DeleteAsync(items[5].Id, Token);
        for (var step = 0; step < 4; step++)
        {
            await review.SkipCommand.ExecuteAsync(null);
        }

        Assert.Equal(items[4].Id, review.Item?.Id);

        await review.SkipCommand.ExecuteAsync(null);

        Assert.Equal(items[6].Id, review.Item?.Id);
    });

    [Fact]
    public Task Preload_HoldsThePreviousTheShownAndTheNextThreeItems_AndLetsGoOfTheRest() => TestApp.RunAsync(async () =>
    {
        var items = await CreateLibraryAsync(8);
        var review = await OpenAsync();
        await TestWait.UntilAsync(() => review.PreparedCount == 4, () => "review.PreparedCount == 4");
        Assert.Equal(items.Take(4).Select(item => item.Id), review.PreparedIds.OrderBy(id => items.Select(item => item.Id).ToList().IndexOf(id)));

        await review.SkipCommand.ExecuteAsync(null);
        await review.SkipCommand.ExecuteAsync(null);
        await TestWait.UntilAsync(() => review.PreparedIds.Contains(items[5].Id), () => "review.PreparedIds.Contains(items[5].Id)");

        Assert.Equal(5, review.PreparedCount);
        Assert.DoesNotContain(items[0].Id, review.PreparedIds);
        Assert.Contains(items[1].Id, review.PreparedIds);
    });

    [Fact]
    public Task Deactivate_LetsGoOfEverythingPrepared() => TestApp.RunAsync(async () =>
    {
        await CreateLibraryAsync(4);
        var review = await OpenAsync();
        await TestWait.UntilAsync(() => review.PreparedCount == 4, () => "review.PreparedCount == 4");

        review.Deactivate();

        Assert.Equal(0, review.PreparedCount);
        Assert.False(review.IsActive);
        Assert.Null(review.Item);
    });

    [Fact]
    public Task Step_ToAPreloadedItem_ShowsWithinTheTarget() => TestApp.RunAsync(async () =>
    {
        const int Count = 300;
        await CreateLibraryAsync(Count);
        var review = await OpenAsync();
        await TestWait.UntilAsync(() => review.PreparedCount == 4, () => "review.PreparedCount == 4");

        var steps = new List<double>();
        for (var index = 0; index < 20; index++)
        {
            await review.SkipCommand.ExecuteAsync(null);
            steps.Add(review.LastStepMilliseconds);
            await TestWait.UntilAsync(() => review.PreparedCount == 5 || review.PreparedCount == 4, () => "review.PreparedCount == 5 || review.PreparedCount == 4");
            await Task.Delay(30, Token);
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"Preloaded step over {Count} items (ms): min {steps.Min():F1}, median {steps.Order().ElementAt(steps.Count / 2):F1}, max {steps.Max():F1}; all: {string.Join(' ', steps.Select(step => step.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)))}");
        Assert.Equal(21, review.Number);
        if (TestPerformance.Enabled)
        {
            Assert.True(steps.Order().ElementAt(steps.Count / 2) < 100, "the median preloaded step is under 100 ms (D021)");
        }
    });

    public async ValueTask DisposeAsync() => await app.DisposeAsync();

    private SingleReviewViewModel NewReview(UnsavedChangesGuard? guard = null) =>
        new(app.Services.GetRequiredService<ISender>(), app.Services.GetRequiredService<PreviewLoader>(), TestLocalizer.EnUs(), guard);

    private async Task<SingleReviewViewModel> OpenAsync(Action? onClose = null)
    {
        var review = NewReview();
        await review.OpenAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst, onClose ?? (() => { }));
        return review;
    }

    private static void AddMissingFileDecoder(IServiceCollection services) => services.AddSingleton<IPreviewDecoder, MissingFileDecoder>();

    private Task<IReadOnlyList<MediaItem>> CreateLibraryAsync(int count) => ReviewTestLibrary.CreateAsync(app, count);

    // The items have no files, so the screen-sized image can't be read, as for a file that went missing.
    private sealed class MissingFileDecoder : IPreviewDecoder
    {
        public Task<DecodedImage> DecodeAsync(MediaContent content, int? maxLongestEdge, CancellationToken cancellationToken) =>
            throw new FileNotFoundException("The file is not there.");
    }

    // Answers Re-analyze as the job system would, without starting a real job.
    private sealed class QueuingSender(ISender inner) : MediaFileClassifier.Testing.UseCases.ForwardingSender(inner)
    {
        public List<Id<MediaItem>> Reanalyzed { get; } = [];

        public override async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is ReanalyzeItemsCommand command)
            {
                Reanalyzed.AddRange(command.ItemIds);
                return (TResponse)(object)new ReanalyzeItemsResult(Id<ProcessingJob>.New(), [.. command.ItemIds]);
            }

            return await base.Send(request, cancellationToken);
        }
    }

    // Holds the first progress read until released, and tells whether the first item was asked for meanwhile.
    private sealed class HeldProgressSender(ISender inner) : MediaFileClassifier.Testing.UseCases.ForwardingSender(inner)
    {
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int held;

        public bool PageAnswered { get; private set; }

        public bool DetailsSentWhileHeld { get; private set; }

        public void Release() => release.TrySetResult();

        public override Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            switch (request)
            {
                case GetReviewProgressQuery when Interlocked.Exchange(ref held, 1) == 0:
                    return HoldAsync(request, cancellationToken);
                case GetReviewQueuePageQuery:
                    return AnswerPageAsync(request, cancellationToken);
                case GetItemDetailsQuery when !release.Task.IsCompleted:
                    DetailsSentWhileHeld = true;
                    break;
            }

            return base.Send(request, cancellationToken);
        }

        private async Task<TResponse> HoldAsync<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken)
        {
            await release.Task.WaitAsync(cancellationToken);
            return await base.Send(request, cancellationToken);
        }

        // Completes the page by hand, so the caller's continuation is queued on the UI thread before PageAnswered is set.
        private Task<TResponse> AnswerPageAsync<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken)
        {
            // Without RunContinuationsAsynchronously on purpose (unlike docs/testing.md asks): SetResult must queue the
            // caller's continuation before PageAnswered is set.
            var answered = new TaskCompletionSource<TResponse>();
            _ = Task.Run(
                async () =>
                {
                    try
                    {
                        answered.SetResult(await base.Send(request, cancellationToken));
                    }
                    catch (Exception ex)
                    {
                        answered.SetException(ex);
                    }

                    PageAnswered = true;
                },
                cancellationToken);
            return answered.Task;
        }
    }

    // Holds the write of a skip until the test lets it go, so the step is stopped at a known point.
    private sealed class GatedSkipSender(ISender inner) : MediaFileClassifier.Testing.UseCases.ForwardingSender(inner)
    {
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool armed;

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Arm() => armed = true;

        public void Release() => release.TrySetResult();

        public override async Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default)
        {
            if (armed && request is SkipReviewItemCommand)
            {
                Entered.TrySetResult();
                await release.Task.WaitAsync(cancellationToken);
            }

            await base.Send(request, cancellationToken);
        }
    }
}
