using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Review;
using MediaFileClassifier.Ui.ViewModels.Review;
using MediaFileClassifier.UseCases.Review.ReanalyzeItems;
using MediaFileClassifier.UseCases.Review.ReviewItems;
using MediaFileClassifier.UseCases.Review.UndoReviewAction;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Review;

/// <summary>
/// The review grid's actions on the selection (E08-S04-T02): Accept, Reject, Re-analyze, Accept all on the page, the
/// confirmations, Stop and Undo, with real library storage in a temporary folder.
/// </summary>
public sealed class ReviewGridActionsTests : IAsyncDisposable
{
    private readonly FakeDialog dialog = new();
    private readonly TestServices app;

    public ReviewGridActionsTests()
    {
        app = TestServices.Build(configure: services =>
        {
            services.AddSingleton<Infrastructure.Abstractions.Jobs.IJobProgress>(new FakeJobProgress());
            services.AddSingleton<IReviewGridDialog>(dialog);
        });
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ReviewGridViewModel Grid => current ?? app.Services.GetRequiredService<ReviewGridViewModel>();

    private ReviewUndoStack Undo => app.Services.GetRequiredService<ReviewUndoStack>();

    private IOpenLibrary Library => app.Services.GetRequiredService<ILibrarySession>().Current!;

    [Fact]
    public async Task Accept_ReviewsTheSelection_TakesItsTilesOffThePage_AndOffersUndo()
    {
        var items = await OpenAsync(4);
        Grid.Select(Grid.Tiles[1], ReviewSelectMode.Replace);
        Grid.Select(Grid.Tiles[2], ReviewSelectMode.Toggle);

        await Grid.AcceptCommand.ExecuteAsync(null);

        Assert.Equal([items[0].Id, items[3].Id], Grid.Tiles.Select(tile => tile.Id));
        Assert.False(Grid.HasSelection);
        Assert.Equal("Accepted 2", Grid.UndoText);
        Assert.True(Grid.CanUndo);
        Assert.Equal(2, Grid.TotalPending);
        Assert.Equal(ReviewOutcome.Accepted, (await Library.Items.GetAsync(items[1].Id, Token))!.ReviewOutcome);
    }

    [Fact]
    public async Task Accept_WithNothingSelected_ActsOnTheFocusedTile()
    {
        var items = await OpenAsync(3);
        Grid.Focus(Grid.Tiles[1]);

        await Grid.AcceptCommand.ExecuteAsync(null);

        Assert.Equal([items[0].Id, items[2].Id], Grid.Tiles.Select(tile => tile.Id));
        Assert.Same(Grid.Tiles[1], Grid.FocusedTile);
    }

    [Fact]
    public async Task Reject_ReviewsTheSelectionAsRejected()
    {
        var items = await OpenAsync(3);
        Grid.Select(Grid.Tiles[0], ReviewSelectMode.Replace);

        await Grid.RejectCommand.ExecuteAsync(null);

        Assert.Equal(2, Grid.Tiles.Count);
        Assert.Equal("Rejected 1", Grid.UndoText);
        Assert.Equal(ReviewOutcome.Rejected, (await Library.Items.GetAsync(items[0].Id, Token))!.ReviewOutcome);
    }

    [Fact]
    public async Task Accept_LeavesOutOfflineTiles_AndIsDisabledWhenOnlyOfflineOnesAreSelected()
    {
        var items = await OpenAsync(3);
        MakeOffline(1);
        Grid.Select(Grid.Tiles[1], ReviewSelectMode.Replace);

        Assert.False(Grid.CanAccept);
        Assert.Equal("Offline items can't be accepted", Grid.AcceptDisabledReason);
        Assert.True(Grid.CanAct);

        Grid.SelectAll();
        Assert.True(Grid.CanAccept);
        await Grid.AcceptCommand.ExecuteAsync(null);

        Assert.Equal([items[1].Id], Grid.Tiles.Select(tile => tile.Id));
    }

    [Fact]
    public async Task ManyItems_AskInTheBarFirst_AndCancelChangesNothing()
    {
        await OpenAsync(ReviewGridViewModel.ConfirmAbove + 5);
        Grid.SelectAll();

        await Grid.AcceptCommand.ExecuteAsync(null);

        Assert.True(Grid.IsAsking);
        Assert.Equal("Accept 25 items?", Grid.AskQuestion);
        Assert.Equal("Accept 25", Grid.AskConfirmText);
        Assert.Equal(25, Grid.Tiles.Count);

        Grid.CancelPendingCommand.Execute(null);

        Assert.False(Grid.IsAsking);
        Assert.Equal(25, Grid.Tiles.Count);
        Assert.Equal(25, Grid.SelectedCount);
    }

    [Fact]
    public async Task ManyItems_RunOnConfirm()
    {
        await OpenAsync(ReviewGridViewModel.ConfirmAbove + 1);
        Grid.SelectAll();
        await Grid.RejectCommand.ExecuteAsync(null);
        Assert.StartsWith("Reject 21 items?", Grid.AskQuestion, StringComparison.Ordinal);

        await Grid.ConfirmPendingCommand.ExecuteAsync(null);

        Assert.Empty(Grid.Tiles);
        Assert.False(Grid.IsAsking);
        Assert.Equal("Rejected 21", Grid.UndoText);
        Assert.True(Grid.IsPageDone);
    }

    [Fact]
    public async Task SmallSelections_RunWithoutAsking()
    {
        await OpenAsync(ReviewGridViewModel.ConfirmAbove + 1);
        Grid.Select(Grid.Tiles[0], ReviewSelectMode.Replace);
        Grid.Select(Grid.Tiles[ReviewGridViewModel.ConfirmAbove - 1], ReviewSelectMode.Range);
        Assert.Equal(ReviewGridViewModel.ConfirmAbove, Grid.SelectedCount);

        await Grid.AcceptCommand.ExecuteAsync(null);

        Assert.False(Grid.IsAsking);
        Assert.Single(Grid.Tiles);
    }

    [Fact]
    public async Task AcceptPage_AlwaysAsks_ThenAcceptsEveryAvailableTile_AndLeavesTheOfflineOnesOut()
    {
        var items = await OpenAsync(4);
        MakeOffline(0);
        dialog.Answer = false;

        await Grid.AcceptPageCommand.ExecuteAsync(null);

        Assert.Equal(4, Grid.Tiles.Count);
        var asked = Assert.Single(dialog.Asked);
        Assert.Equal("Accept the AI results of 3 items?", asked.Question);
        Assert.Equal("1 offline items are left out.", asked.OfflineText);
        Assert.Equal("Accept 3", asked.AcceptText);

        dialog.Answer = true;
        await Grid.AcceptPageCommand.ExecuteAsync(null);

        Assert.Equal([items[0].Id], Grid.Tiles.Select(tile => tile.Id));
        Assert.Equal("Accepted 3", Grid.UndoText);
    }

    [Fact]
    public async Task AcceptPage_WhenThePageChangesWhileAsking_DoesNotAcceptWhatTheUserWasNotAskedAbout()
    {
        var items = await OpenAsync(3);
        dialog.Answer = true;
        dialog.WhileAsking = () => Grid.Tiles.RemoveAt(0);

        await Grid.AcceptPageCommand.ExecuteAsync(null);

        Assert.Equal(2, Grid.Tiles.Count);
        Assert.Null(Grid.UndoText);
        Assert.NotEqual(ReviewOutcome.Accepted, (await Library.Items.GetAsync(items[1].Id, Token))!.ReviewOutcome);
    }

    [Fact]
    public async Task Reanalyze_QueuesTheItems_AndTakesTheirTilesOffThePage()
    {
        var sender = new QueuingSender(app.Services.GetRequiredService<ISender>());
        var items = await OpenAsync(3, sender);
        Grid.Select(Grid.Tiles[0], ReviewSelectMode.Replace);

        await Grid.ReanalyzeCommand.ExecuteAsync(null);

        Assert.Equal([items[0].Id], sender.Reanalyzed);
        Assert.Equal(2, Grid.Tiles.Count);
        Assert.Null(Grid.ActionError);
    }

    [Fact]
    public async Task Reanalyze_WhenNothingCanBeQueued_ShowsAnError_AndKeepsTheTiles()
    {
        await OpenAsync(2);
        Grid.SelectAll();

        await Grid.ReanalyzeCommand.ExecuteAsync(null);

        Assert.NotNull(Grid.ActionError);
        Assert.Equal(2, Grid.Tiles.Count);
    }

    [Fact]
    public async Task Undo_TakesBackTheLastAction_AndTheTilesComeBack()
    {
        var items = await OpenAsync(3);
        Grid.Select(Grid.Tiles[0], ReviewSelectMode.Replace);
        await Grid.AcceptCommand.ExecuteAsync(null);
        Assert.Equal(2, Grid.Tiles.Count);

        await Grid.UndoCommand.ExecuteAsync(null);

        Assert.Equal(items.Select(item => item.Id), Grid.Tiles.Select(tile => tile.Id));
        Assert.Null(Grid.UndoText);
        Assert.False(Grid.CanUndo);
        Assert.Equal(ReviewStatus.Unreviewed, (await Library.Items.GetAsync(items[0].Id, Token))!.ReviewStatus);
    }

    [Fact]
    public async Task Stop_CancelsARunningAction_AndThePageIsReadAgain()
    {
        var sender = new GatedSender(app.Services.GetRequiredService<ISender>());
        await OpenAsync(3, sender);
        Grid.SelectAll();

        var running = Grid.AcceptCommand.ExecuteAsync(null);
        await sender.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
        Assert.True(Grid.IsActing);
        Grid.StopCommand.Execute(null);
        await running;

        Assert.False(Grid.IsActing);
        Assert.Equal(3, Grid.Tiles.Count);
        Assert.False(Grid.IsLoading);
    }

    [Fact]
    public async Task Keys_ActOnTheGridSelection_OnlyWhileTheGridIsOpenAndSomethingIsToDo()
    {
        await ReviewTestLibrary.CreateAsync(app, 3);
        var commands = app.Services.GetRequiredService<CommandRegistry>();
        var accept = commands[SingleReviewCommands.Accept];
        Assert.False(accept.IsApplicable);

        await Grid.OpenAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst);
        Assert.False(accept.IsApplicable);
        Assert.False(commands[SingleReviewCommands.Leave].IsApplicable);

        Grid.Select(Grid.Tiles[0], ReviewSelectMode.Replace);
        Assert.True(accept.IsApplicable);
        Assert.True(commands[SingleReviewCommands.Reject].IsApplicable);
        Assert.True(commands[SingleReviewCommands.Leave].IsApplicable);
        Assert.False(commands[SingleReviewCommands.Undo].IsApplicable);

        await accept.ExecuteAsync();

        Assert.Equal(2, Grid.Tiles.Count);
        Assert.True(commands[SingleReviewCommands.Undo].IsApplicable);
        Grid.Select(Grid.Tiles[0], ReviewSelectMode.Replace);
        await commands[SingleReviewCommands.Leave].ExecuteAsync();
        Assert.False(Grid.HasSelection);
    }

    public async ValueTask DisposeAsync() => await app.DisposeAsync();

    private async Task<IReadOnlyList<MediaFileClassifier.Domain.Media.MediaItem>> OpenAsync(int count, ISender? sender = null)
    {
        var items = await ReviewTestLibrary.CreateAsync(app, count);
        var grid = sender is null
            ? app.Services.GetRequiredService<ReviewGridViewModel>()
            : new ReviewGridViewModel(
                sender,
                app.Services.GetRequiredService<ThumbnailLoader>(),
                app.Services.GetRequiredService<Localizer>(),
                null,
                Undo,
                dialog);
        current = grid;
        await grid.OpenAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst);
        return items;
    }

    private ReviewGridViewModel? current;

    // Swaps a tile for an offline copy, as one whose folder is offline.
    private void MakeOffline(int index)
    {
        var grid = Grid;
        var old = grid.Tiles[index];
        var summary = old.Data.Summary with { IsFolderOffline = true };
        grid.Tiles[index] = new ReviewTileViewModel(
            old.Data with { Summary = summary },
            old.Position,
            old.Before,
            app.Services.GetRequiredService<ThumbnailLoader>(),
            app.Services.GetRequiredService<Localizer>(),
            200);
    }

    private sealed class FakeDialog : IReviewGridDialog
    {
        public bool Answer { get; set; } = true;

        public List<AcceptPageConfirmationViewModel> Asked { get; } = [];

        public Action? WhileAsking { get; set; }

        public Task<bool> AskAsync(AcceptPageConfirmationViewModel confirmation)
        {
            Asked.Add(confirmation);
            WhileAsking?.Invoke();
            return Task.FromResult(Answer);
        }
    }

    // Answers Re-analyze as the job system would, which the test app does not have.
    private sealed class QueuingSender(ISender inner) : MediaFileClassifier.Testing.UseCases.ForwardingSender(inner)
    {
        public List<Id<MediaFileClassifier.Domain.Media.MediaItem>> Reanalyzed { get; } = [];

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

    // Holds a review action until it is cancelled, so the test can stop it while it runs.
    private sealed class GatedSender(ISender inner) : MediaFileClassifier.Testing.UseCases.ForwardingSender(inner)
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is ReviewItemsCommand)
            {
                Entered.TrySetResult();
                await TestWait.NeverAsync(cancellationToken);
            }

            return await base.Send(request, cancellationToken);
        }
    }
}
