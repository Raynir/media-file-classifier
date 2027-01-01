#pragma warning disable RS0030 // wall-clock reads in test data or the real clock for the code under test, MFC-1137
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.Ui.ViewModels.Review;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Review;

/// <summary>
/// The New suggestions entry and the queue it opens (E08-S06-T04) with real library storage: the panel follows what
/// the main content area shows when leaving the queue is asked about, and a library change closes the queue.
/// </summary>
public sealed class NewSuggestionsNavigationTests : IAsyncDisposable
{
    private readonly TestServices app = TestServices.Build(fullStack: true);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IOpenLibrary Library => app.Services.GetRequiredService<ILibrarySession>().Current!;

    private ShellRegions Regions => app.Services.GetRequiredService<ShellRegions>();

    private UnsavedChangesGuard Guard => app.Services.GetRequiredService<UnsavedChangesGuard>();

    [Fact]
    public async Task LeavingTheQueueWithChoices_Stay_KeepsTheEntryAndTheQueue_Discard_SelectsTheNewEntry()
    {
        // On the UI thread, like the app: the panel posts its refreshes there, and from a worker thread they could land mid-test.
        await TestApp.RunAsync(async () =>
        {
            var panel = await OpenPanelAsync();
            var queue = await OpenQueueAsync(panel);
            Assert.Single(queue.ChangedRows).Choose(FieldResolution.AcceptNew);
            var allMedia = panel.Sections[0].Entries[0];
            var scope = app.Services.GetRequiredService<LibraryItemsSource>().Scope;

            Guard.Ask = _ => Task.FromResult(UnsavedChangesChoice.Stay);
            panel.Select(allMedia);

            Assert.Same(NewSuggestions(panel), panel.SelectedEntry);
            Assert.Same(NewSuggestions(panel), panel.SelectedItem);
            Assert.Same(queue, Regions.Browser);
            Assert.Equal(scope, app.Services.GetRequiredService<LibraryItemsSource>().Scope);

            Guard.Ask = _ => Task.FromResult(UnsavedChangesChoice.Discard);
            panel.Select(allMedia);

            await TestWait.UntilAsync(() => ReferenceEquals(panel.SelectedEntry, allMedia), () => "ReferenceEquals(panel.SelectedEntry, allMedia)");
            Assert.IsType<ThumbnailGridViewModel>(Regions.Browser);
        });
    }

    [Fact]
    public async Task ClosingTheQueue_HighlightsTheBrowsersEntry_SoTheQueueCanBeOpenedAgain()
    {
        // On the UI thread, like the app: the panel posts its refreshes there, and from a worker thread they could land mid-test.
        await TestApp.RunAsync(async () =>
        {
            var panel = await OpenPanelAsync();
            var queue = await OpenQueueAsync(panel);

            await queue.CloseCommand.ExecuteAsync(null);

            Assert.Same(panel.Sections[0].Entries[0], panel.SelectedEntry);
            Assert.False(NewSuggestions(panel).IsSelected);
            panel.SelectedItem = NewSuggestions(panel);
            Assert.IsType<RunComparisonViewModel>(Regions.Browser);
        });
    }

    [Fact]
    public async Task LibraryChange_ClosesTheQueueWithoutAsking_AndDropsItsChoices()
    {
        // On the UI thread, like the app: the panel posts its refreshes there, and from a worker thread they could land mid-test.
        await TestApp.RunAsync(async () =>
        {
            var panel = await OpenPanelAsync();
            var queue = await OpenQueueAsync(panel);
            Assert.Single(queue.ChangedRows).Choose(FieldResolution.AcceptNew);
            var asked = 0;
            Guard.Ask = _ =>
            {
                asked++;
                return Task.FromResult(UnsavedChangesChoice.Stay);
            };

            app.Services.GetRequiredService<BrowserPages>().CloseForLibraryChange();

            Assert.IsType<ThumbnailGridViewModel>(Regions.Browser);
            Assert.Equal(0, asked);
            Assert.False(Guard.HasUnsavedChanges);
        });
    }

    [Fact]
    public async Task ShowTags_OverTheQueueWithChoices_RunsWhatFollowsOnlyOnceTheQueueIsLeft()
    {
        await TestApp.RunAsync(async () =>
        {
            var panel = await OpenPanelAsync();
            var queue = await OpenQueueAsync(panel);
            Assert.Single(queue.ChangedRows).Choose(FieldResolution.AcceptNew);
            var pages = app.Services.GetRequiredService<BrowserPages>();
            var shown = 0;

            Guard.Ask = _ => Task.FromResult(UnsavedChangesChoice.Stay);
            pages.ShowTags(() => shown++);

            Assert.Same(queue, Regions.Browser);
            Assert.Equal(0, shown);

            Guard.Ask = _ => Task.FromResult(UnsavedChangesChoice.Discard);
            pages.ShowTags(() => shown++);

            await TestWait.UntilAsync(() => shown == 1, () => "the Tags page");
            Assert.True(pages.IsTagsShown);
            pages.ShowBrowser();
            Assert.IsType<ThumbnailGridViewModel>(Regions.Browser);
        });
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();

    private static NavigationEntry NewSuggestions(NavigationPanelViewModel panel) =>
        panel.Sections[0].Entries.Single(entry => entry.Key == LibraryNavigation.NewSuggestionsKey);

    private async Task<RunComparisonViewModel> OpenQueueAsync(NavigationPanelViewModel panel)
    {
        panel.Select(NewSuggestions(panel));
        var queue = Assert.IsType<RunComparisonViewModel>(Regions.Browser);
        await queue.Loading;
        await TestWait.UntilAsync(() => queue.ChangedRows.Count > 0, () => "queue.ChangedRows.Count > 0");
        return queue;
    }

    // A library with one indexed item whose describer run waits as a staged run with a new title.
    private async Task<NavigationPanelViewModel> OpenPanelAsync()
    {
        await app.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand("Family", app.Root), Token);
        var photos = IndexedFolder.Create(Library.Library.Id, Path.Combine(app.Root, "photos"), Path.Combine(app.Root, "photos"), DateTimeOffset.UtcNow);
        await Library.Folders.AddAsync(photos, Token);
        var model = ModelRegistration.Create("local", "llava", "1", null, null, DateTimeOffset.UtcNow);
        await Library.Models.AddAsync(model, Token);
        var now = DateTimeOffset.UtcNow;
        var item = MediaItem.Discover(photos.Id, RelativePath.From("beach.jpg"), MediaType.Image, 1, now, now, null, now);
        item.ChangeStatus(MediaItemStatus.Pending, now);
        item.ChangeStatus(MediaItemStatus.Indexed, now);
        await Library.Items.AddRangeAsync([item], Token);
        await StoreRunAsync(item.Id, model, "Beach", staged: false);
        await StoreRunAsync(item.Id, model, "Beach day", staged: true);

        var panel = app.Services.GetRequiredService<NavigationPanelViewModel>();
        await panel.ActivateAsync();
        return panel;
    }

    private async Task StoreRunAsync(Id<MediaItem> itemId, ModelRegistration model, string title, bool staged)
    {
        var now = DateTimeOffset.UtcNow;
        var run = AnalysisRun.Start(itemId, AnalyzerKeys.Describer, model, "p1", now);
        run.Complete(now);
        var values = new[] { AiFieldValue.For(run, DescriptiveField.Title, FieldValue.FromText(title), null, now) };
        var state = AnalyzerState.Done(itemId, AnalyzerKeys.Describer, run.Id, now);
        if (staged)
        {
            await Library.AnalyzerStates.StageRunAsync(run, values, [], state, Token);
        }
        else
        {
            await Library.AnalyzerStates.ApplyRunAsync(run, values, [], 1, state, Token);
        }
    }
}
