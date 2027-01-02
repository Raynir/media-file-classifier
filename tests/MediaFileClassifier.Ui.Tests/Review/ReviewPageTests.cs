using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.Review;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.Ui.ViewModels.Review;
using MediaFileClassifier.Ui.Views.Review;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.Concurrent;
#pragma warning disable RS0030 // wall-clock reads in test data or the real clock for the code under test, MFC-1137

namespace MediaFileClassifier.Ui.Tests.Review;

/// <summary>
/// The Pending review entry and the Review page (E08-S01-T04) with real library storage in a temporary folder.
/// </summary>
public sealed class ReviewPageTests : IAsyncDisposable
{
    private readonly TestServices app = TestServices.Build(configure: services => services.AddSingleton<Infrastructure.Abstractions.Jobs.IJobProgress>(new FakeJobProgress()));
    private IndexedFolder? photos;
    private ModelRegistration? model;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IOpenLibrary Library => app.Services.GetRequiredService<ILibrarySession>().Current!;

    [Fact]
    public async Task PendingReviewEntry_CountsAnalysedUnreviewedItems_AndFollowsReviews()
    {
        var items = await CreateLibraryAsync(analysed: 3, unanalysed: 2);
        var panel = app.Services.GetRequiredService<NavigationPanelViewModel>();
        await panel.ActivateAsync();
        var entry = panel.Sections[0].Entries.Single(candidate => candidate.Key == LibraryNavigation.PendingReviewKey);

        Assert.Equal(3, entry.Count);
        Assert.Equal("3", entry.CountText);

        await Library.Items.SetReviewAsync([items[0].Id], ReviewOutcome.Accepted, DateTimeOffset.UtcNow, Token);
        await panel.RefreshAsync();

        Assert.Equal(2, entry.Count);
    }

    [Fact]
    public async Task PendingReviewEntry_HidesTheCountAtZero_AndOpensTheReviewPage()
    {
        await CreateLibraryAsync(analysed: 0, unanalysed: 2);
        var panel = app.Services.GetRequiredService<NavigationPanelViewModel>();
        var regions = app.Services.GetRequiredService<ShellRegions>();
        var grid = new StubPage();
        regions.Browser = grid;
        await panel.ActivateAsync();
        var entry = panel.Sections[0].Entries.Single(candidate => candidate.Key == LibraryNavigation.PendingReviewKey);

        Assert.Null(entry.CountText);

        panel.Select(entry);
        Assert.Same(app.Services.GetRequiredService<ReviewPageViewModel>(), regions.Browser);

        // Another entry brings the browser back.
        panel.Select(panel.Sections[0].Entries[1]);
        Assert.Same(grid, regions.Browser);
    }

    [Fact]
    public Task Page_ShowsProgressOfTheLibrary_AndOfAFolder() => TestApp.RunAsync(async () =>
    {
        var items = await CreateLibraryAsync(analysed: 4, unanalysed: 1);
        await Library.Items.SetReviewAsync([items[0].Id], ReviewOutcome.Edited, DateTimeOffset.UtcNow, Token);
        var page = app.Services.GetRequiredService<ReviewPageViewModel>();

        await page.ActivateAsync();

        Assert.Equal(new ReviewProgress(1, 3), page.Progress);
        Assert.True(page.HasWork);
        Assert.Equal("3 left", page.LeftText);
        Assert.Equal("1 of 4 reviewed (25%)", page.ProgressText);
        Assert.Equal("Review progress, 1 of 4 reviewed", page.ProgressLabel);
        Assert.Equal(25, page.ProgressPercent);
        Assert.Equal(["Whole library", "Folder: photos"], page.ScopeOptions.Select(option => option.Label));

        page.SelectedScope = page.ScopeOptions[1];
        await TestWait.UntilAsync(() => page.Progress is not null, () => "page.Progress is not null");
        Assert.Equal(new ReviewProgress(1, 3), page.Progress);
        page.Deactivate();
    });

    [Fact]
    public Task Page_HasThePageSizeInTheFooter_AndOneControlHeightInItsRows() => TestApp.RunAsync(async () =>
    {
        await CreateLibraryAsync(analysed: 2, unanalysed: 0);
        var page = app.Services.GetRequiredService<ReviewPageViewModel>();
        await page.ActivateAsync();
        var window = new Window { Width = 1200, Height = 800, Content = new ReviewPageView { DataContext = page } };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var named = window.GetVisualDescendants().OfType<Control>().Where(control => control.Name is not null).ToList();

        Assert.Equal("PageFooter", named.Single(control => control.Name == "PageSizeBox").GetVisualParent<Grid>()?.Name);
        Assert.All(
            named.Where(control => control.Name is "ScopeBox" or "StartButton" or "AcceptPageButton" or "PageSizeBox" or "NextPageButton"),
            control => Assert.Equal(34, control.Bounds.Height));
        window.Close();
        page.Deactivate();
    });

    [Fact]
    public Task Page_ShowsTheStates_ForAllReviewedAndAnEmptyScope() => TestApp.RunAsync(async () =>
    {
        var items = await CreateLibraryAsync(analysed: 1, unanalysed: 0);
        var page = app.Services.GetRequiredService<ReviewPageViewModel>();

        // A scope change starts a grid load nothing awaits, so this runs on the UI thread as in the app: off it, the
        // loads resume on pool threads and change the tiles while Deactivate clears them (MFC-1192).
        var uiThread = Environment.CurrentManagedThreadId;
        var changedOn = new ConcurrentQueue<int>();
        page.Grid!.Tiles.CollectionChanged += (_, _) => changedOn.Enqueue(Environment.CurrentManagedThreadId);
        await page.ActivateAsync();
        Assert.True(page.HasWork);
        Assert.False(page.IsCaughtUp);

        await Library.Items.SetReviewAsync([items[0].Id], ReviewOutcome.Rejected, DateTimeOffset.UtcNow, Token);
        await page.RefreshAsync();
        Assert.True(page.IsCaughtUp);
        Assert.False(page.HasWork);
        Assert.False(page.IsNothingAnalysed);

        // A folder with nothing pending shows the empty-scope state, not "all caught up".
        page.SelectedScope = page.ScopeOptions[1];
        await TestWait.UntilAsync(() => page.Progress is not null, () => "page.Progress is not null");
        Assert.True(page.IsScopeEmpty);
        Assert.False(page.IsCaughtUp);
        page.ShowWholeLibraryCommand.Execute(null);
        await TestWait.UntilAsync(() => page.Progress is not null, () => "page.Progress is not null");
        Assert.True(page.IsCaughtUp);
        page.Deactivate();
        Assert.NotEmpty(changedOn);
        Assert.All(changedOn, thread => Assert.Equal(uiThread, thread));
    });

    [Fact]
    public async Task Page_ShowsNothingToReviewYet_WhenNoItemIsAnalysed()
    {
        await CreateLibraryAsync(analysed: 0, unanalysed: 2);
        var page = app.Services.GetRequiredService<ReviewPageViewModel>();

        await page.ActivateAsync();

        Assert.True(page.IsNothingAnalysed);
        Assert.False(page.IsCaughtUp);
        Assert.Equal(string.Empty, page.ProgressText);
        page.Deactivate();
    }

    [Fact]
    public async Task ReviewCommand_IsDisabledWithAReason_UntilSomethingWaits()
    {
        var items = await CreateLibraryAsync(analysed: 1, unanalysed: 0);
        var pending = app.Services.GetRequiredService<PendingReviewCount>();
        var command = app.Services.GetRequiredService<CommandRegistry>()[ReviewCommands.ReviewPending];
        var panel = app.Services.GetRequiredService<NavigationPanelViewModel>();
        await panel.ActivateAsync();

        Assert.Equal(1, pending.Value);
        command.Refresh();
        Assert.True(command.IsEnabled);

        await Library.Items.SetReviewAsync([items[0].Id], ReviewOutcome.Accepted, DateTimeOffset.UtcNow, Token);
        await panel.RefreshAsync();
        command.Refresh();

        Assert.False(command.IsEnabled);
        Assert.Equal("Nothing is waiting for review", command.DisabledReason);
    }

    [Fact]
    public async Task ReviewCommand_SelectsThePendingReviewEntry_AndOpensThePage()
    {
        await CreateLibraryAsync(analysed: 1, unanalysed: 0);
        var panel = app.Services.GetRequiredService<NavigationPanelViewModel>();
        var regions = app.Services.GetRequiredService<ShellRegions>();
        await panel.ActivateAsync();

        await app.Services.GetRequiredService<CommandRegistry>()[ReviewCommands.ReviewPending].ExecuteAsync();

        Assert.Equal(LibraryNavigation.PendingReviewKey, panel.SelectedEntry?.Key);
        Assert.Same(app.Services.GetRequiredService<ReviewPageViewModel>(), regions.Browser);
    }

    [Fact]
    public async Task Page_ShowsAFailure_WhenTheProgressCannotBeLoaded()
    {
        var page = new ReviewPageViewModel(new ThrowingSender(), app.Services.GetRequiredService<ILibrarySession>(), TestLocalizer.EnUs());

        await page.RefreshAsync();

        Assert.True(page.LoadFailed);
        Assert.False(page.IsLoading);
        Assert.Null(page.Progress);
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();

    private async Task<IReadOnlyList<MediaItem>> CreateLibraryAsync(int analysed, int unanalysed)
    {
        await app.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand("Family", app.Root), Token);
        photos = IndexedFolder.Create(Library.Library.Id, Path.Combine(app.Root, "photos"), Path.Combine(app.Root, "photos"), DateTimeOffset.UtcNow);
        await Library.Folders.AddAsync(photos, Token);
        model = ModelRegistration.Create("local", "clip", "1", null, 4, DateTimeOffset.UtcNow);
        await Library.Models.AddAsync(model, Token);
        var now = DateTimeOffset.UtcNow;
        var items = Enumerable.Range(0, analysed + unanalysed)
            .Select(index =>
            {
                var item = MediaItem.Discover(photos.Id, RelativePath.From($"i{index}.jpg"), MediaType.Image, 1, now, now, null, now.AddMinutes(-index));
                item.ChangeStatus(MediaItemStatus.Pending, now);
                item.ChangeStatus(MediaItemStatus.Indexed, now);
                return item;
            })
            .ToList();
        await Library.Items.AddRangeAsync(items, Token);
        foreach (var item in items.Take(analysed))
        {
            await ApplyRunAsync(item.Id);
        }

        return items;
    }

    private async Task ApplyRunAsync(Id<MediaItem> itemId)
    {
        var run = AnalysisRun.Start(itemId, AnalyzerKeys.Describer, model!, "p1", DateTimeOffset.UtcNow);
        run.Complete(DateTimeOffset.UtcNow);
        var now = DateTimeOffset.UtcNow;
        await Library.AnalyzerStates.ApplyRunAsync(
            run,
            [AiFieldValue.For(run, DescriptiveField.Title, FieldValue.FromText("Dog"), null, now)],
            [TagAssignment.Ai(run, TagName.From("dog"), null, now)],
            1,
            AnalyzerState.Done(itemId, AnalyzerKeys.Describer, run.Id, now),
            Token);
    }

    private sealed class ThrowingSender : MediaFileClassifier.Testing.UseCases.FakeSender
    {
        public override Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            Task.FromException<TResponse>(new InvalidOperationException("The library is busy."));
    }

    private sealed class StubPage : Ui.ViewModels.ViewModelBase;
}
