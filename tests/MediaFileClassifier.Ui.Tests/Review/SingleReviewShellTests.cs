using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Previews;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Review;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels.Review;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Review;

/// <summary>
/// Single review in the shell (E08-S02-T01, T02): Start reviewing opens it full window and leaving brings the Review
/// page back, its commands apply only while it is open and the action fits, and the editor saves with the Edited
/// outcome only while the review is editing (T03).
/// </summary>
public sealed class SingleReviewShellTests : IAsyncDisposable
{
    private readonly TestServices app = TestServices.Build(configure: services => services
        .AddSingleton<IPreviewDecoder, MissingFileDecoder>()
        .AddSingleton<Infrastructure.Abstractions.Jobs.IJobProgress>(new FakeJobProgress()));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ShellRegions Regions => app.Services.GetRequiredService<ShellRegions>();

    private SingleReviewViewModel Review => app.Services.GetRequiredService<SingleReviewViewModel>();

    private CommandRegistry Commands => app.Services.GetRequiredService<CommandRegistry>();

    [Fact]
    public async Task StartReviewing_OpensSingleReviewFullWindow_AndLeavingBringsTheReviewPageBack()
    {
        await ReviewTestLibrary.CreateAsync(app, 2);
        var pages = app.Services.GetRequiredService<BrowserPages>();
        var page = app.Services.GetRequiredService<ReviewPageViewModel>();
        pages.ShowReview();
        await TestWait.UntilAsync(() => page.Progress is not null, () => "page.Progress is not null");
        Assert.False(Regions.IsFullWindow);
        Assert.True(Regions.IsChromeVisible);

        page.StartReviewing();

        Assert.True(pages.IsSingleReviewShown);
        Assert.True(Regions.IsFullWindow);
        Assert.False(Regions.IsChromeVisible);
        Assert.False(Regions.IsToolbarShown);
        await TestWait.UntilAsync(() => Review.HasItem && !Review.IsLoading, () => "the first item and its editor load");

        await Review.LeaveAsync();

        Assert.False(pages.IsSingleReviewShown);
        Assert.False(Regions.IsFullWindow);
        Assert.True(Regions.IsChromeVisible);
        Assert.True(pages.IsReviewShown);
        Assert.False(Review.IsActive);
    }

    [Fact]
    public async Task Commands_ApplyOnlyWhileSingleReviewIsOpenAndTheActionFits()
    {
        await ReviewTestLibrary.CreateAsync(app, 2);
        var pages = app.Services.GetRequiredService<BrowserPages>();
        var page = app.Services.GetRequiredService<ReviewPageViewModel>();
        pages.ShowReview();
        Assert.False(Commands[SingleReviewCommands.Accept].IsApplicable);
        Assert.False(Commands[SingleReviewCommands.Leave].IsApplicable);

        page.StartReviewing();
        await TestWait.UntilAsync(() => Review.HasItem && !Review.IsLoading, () => "the first item and its editor load");

        Assert.True(Commands[SingleReviewCommands.Accept].IsApplicable);
        Assert.True(Commands[SingleReviewCommands.Leave].IsApplicable);
        Assert.True(Commands[SingleReviewCommands.Grid].IsApplicable);
        Assert.False(Commands[SingleReviewCommands.Save].IsApplicable);
        Assert.False(Commands[SingleReviewCommands.Previous].IsApplicable);

        Review.EditCommand.Execute(null);

        Assert.False(Commands[SingleReviewCommands.Accept].IsApplicable);
        Assert.False(Commands[SingleReviewCommands.Grid].IsApplicable);
        Assert.True(Commands[SingleReviewCommands.Save].IsApplicable);
        Assert.True(Commands[SingleReviewCommands.Leave].IsApplicable);
        Review.CancelEdit();
        await Review.LeaveAsync();
    }

    [Fact]
    public async Task Editor_SavesWithTheEditedOutcome_OnlyWhileTheReviewIsEditing()
    {
        await ReviewTestLibrary.CreateAsync(app, 1);
        var review = Review;
        await review.OpenAsync(ReviewQueueScope.Library, ReviewQueueOrder.NewestImportFirst, () => { });
        Assert.Null(review.Editor.SaveReview);

        review.EditCommand.Execute(null);
        Assert.Equal(ReviewOutcome.Edited, review.Editor.SaveReview);
        review.CancelEdit();

        Assert.Null(review.Editor.SaveReview);
        review.Deactivate();
    }

    [Fact]
    public async Task AnotherPage_AsksAboutStagedEditsFirst_ThenLeavesFullWindow()
    {
        await ReviewTestLibrary.CreateAsync(app, 2);
        var browser = new StubBrowser();
        Regions.Browser = browser;
        var pages = app.Services.GetRequiredService<BrowserPages>();
        var guard = app.Services.GetRequiredService<UnsavedChangesGuard>();
        pages.ShowReview();
        app.Services.GetRequiredService<ReviewPageViewModel>().StartReviewing();
        await TestWait.UntilAsync(() => Review.HasItem && !Review.IsLoading, () => "the first item and its editor load");
        Review.EditCommand.Execute(null);
        Review.Editor.Descriptive[0].Text = "Puppy";

        guard.Ask = _ => Task.FromResult(UnsavedChangesChoice.Stay);
        pages.ShowDuplicates();

        Assert.True(pages.IsSingleReviewShown);
        Assert.True(Regions.IsFullWindow);

        guard.Ask = _ => Task.FromResult(UnsavedChangesChoice.Discard);
        pages.ShowDuplicates();

        await TestWait.UntilAsync(() => pages.IsDuplicatesShown, () => "pages.IsDuplicatesShown");
        Assert.False(Regions.IsFullWindow);
        Assert.False(Review.IsActive);
        pages.ShowBrowser();
        Assert.Same(browser, Regions.Browser);
    }

    [Fact]
    public async Task ALibraryChange_LeavesSingleReviewWithoutAsking()
    {
        await ReviewTestLibrary.CreateAsync(app, 2);
        var browser = new StubBrowser();
        Regions.Browser = browser;
        var pages = app.Services.GetRequiredService<BrowserPages>();
        var asked = 0;
        app.Services.GetRequiredService<UnsavedChangesGuard>().Ask = _ =>
        {
            asked++;
            return Task.FromResult(UnsavedChangesChoice.Stay);
        };
        pages.ShowReview();
        app.Services.GetRequiredService<ReviewPageViewModel>().StartReviewing();
        await TestWait.UntilAsync(() => Review.HasItem && !Review.IsLoading, () => "the first item and its editor load");
        Review.EditCommand.Execute(null);
        Review.Editor.Descriptive[0].Text = "Puppy";

        pages.CloseForLibraryChange();

        Assert.Equal(0, asked);
        Assert.False(Regions.IsFullWindow);
        Assert.Same(browser, Regions.Browser);
    }

    public async ValueTask DisposeAsync() => await app.DisposeAsync();

    private sealed class StubBrowser : ViewModels.ViewModelBase;

    private sealed class MissingFileDecoder : IPreviewDecoder
    {
        public Task<DecodedImage> DecodeAsync(MediaContent content, int? maxLongestEdge, CancellationToken cancellationToken) =>
            throw new FileNotFoundException("The file is not there.");
    }
}
