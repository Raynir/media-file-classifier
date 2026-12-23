using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Import;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.Search;
using MediaFileClassifier.Ui.Search.Filters;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.Import;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Browsing;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Import;

/// <summary>
/// Showing the Report page in place of the library view (<see cref="BrowserPages.ShowImportReport"/>) and finding and
/// selecting items from it (<see cref="ImportReportLibrary"/>), with the app's real view parts.
/// </summary>
public sealed class ImportReportLibraryTests : IAsyncLifetime
{
    private readonly StubPage grid = new();
    private ImportReportTestBed bed = null!;

    private T Get<T>()
        where T : notnull => bed.App.Services.GetRequiredService<T>();

    private BrowserPages Pages => Get<BrowserPages>();

    private ShellRegions Regions => Get<ShellRegions>();

    private IImportReportLibrary Library => Get<IImportReportLibrary>();

    public async ValueTask InitializeAsync() => bed = await ImportReportTestBed.CreateAsync(fullStack: true);

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public Task ShowImportReport_TakesTheBrowsersPlace_AndShowBrowserPutsItBack() => TestApp.RunAsync(async () =>
    {
        await ShowLibraryAsync();

        Pages.ShowImportReport();
        Pages.ShowImportReport();

        Assert.True(Pages.IsImportReportShown);
        Assert.IsType<ImportReportViewModel>(Regions.Browser);

        Pages.ShowBrowser();

        Assert.False(Pages.IsImportReportShown);
        Assert.Same(grid, Regions.Browser);
    });

    [Fact]
    public Task ShowImportReport_FromAnotherPage_StillGoesBackToTheBrowser() => TestApp.RunAsync(async () =>
    {
        await ShowLibraryAsync();
        Pages.ShowReview();

        Pages.ShowImportReport();
        Assert.False(Pages.IsReviewShown);
        Pages.ShowDuplicates();
        Assert.False(Pages.IsImportReportShown);
        Pages.ShowImportReport();
        Pages.ShowReview();
        Assert.True(Pages.IsReviewShown);
        Pages.ShowImportReport();
        Pages.ShowBrowser();

        Assert.Same(grid, Regions.Browser);
    });

    [Fact]
    public Task Show_AndSelect_LeaveTheReportAndSelectTheFiles() => TestApp.RunAsync(async () =>
    {
        var items = await ShowLibraryAsync();
        Pages.ShowImportReport();

        var selected = await Library.SelectAsync([items[0].Id, items[2].Id]);

        Assert.Equal(2, selected);
        Assert.False(Pages.IsImportReportShown);
        Assert.True(Get<SelectionModel>().IsSelected(items[0].Id));
        Assert.True(Get<SelectionModel>().IsSelected(items[2].Id));
        Assert.False(Get<SelectionModel>().IsSelected(items[1].Id));

        Pages.ShowImportReport();
        Assert.True(await Library.ShowAsync(items[1].Id));
        Assert.False(Pages.IsImportReportShown);
        Assert.True(Get<SelectionModel>().IsSelected(items[1].Id));
        Assert.False(Get<SelectionModel>().IsSelected(items[0].Id));
    });

    [Fact]
    public Task Open_SelectsTheFile_AndKeepsTheReport() => TestApp.RunAsync(async () =>
    {
        var items = await ShowLibraryAsync();
        Pages.ShowImportReport();

        Assert.True(await Library.OpenAsync(items[1].Id));

        Assert.True(Pages.IsImportReportShown);
        Assert.True(Get<SelectionModel>().IsSelected(items[1].Id));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AFileThatTheViewHides_IsFoundInAllMedia(bool open) => TestApp.RunAsync(async () =>
    {
        var items = await ShowLibraryAsync();
        var navigation = Get<NavigationPanelViewModel>();

        // Favorites hides everything but the first item.
        navigation.Select(Entry(LibraryNavigation.FavoritesKey));
        Get<SearchBarViewModel>().Text = "i000";
        Pages.ShowImportReport();

        var found = open ? await Library.OpenAsync(items[1].Id) : await Library.ShowAsync(items[1].Id);

        Assert.True(found);
        Assert.Equal(open, Pages.IsImportReportShown);
        Assert.True(Get<SelectionModel>().IsSelected(items[1].Id));
        Assert.Same(Entry(LibraryNavigation.AllMediaKey), navigation.SelectedEntry);
        Assert.Equal(string.Empty, Get<SearchBarViewModel>().Text);
        Assert.Equal(0, Get<FilterBarViewModel>().ActiveCount);
    });

    [Fact]
    public Task AFileThatASearchHides_IsFoundWithTheSearchCleared() => TestApp.RunAsync(async () =>
    {
        var items = await ShowLibraryAsync();
        var results = Get<IMediaResultSource>();
        Get<SearchBarViewModel>().SearchForText("i000");
        await TestWait.UntilAsync(token => results.CountAsync(token), count => count == 1, count => $"one hit; {count}");
        Pages.ShowImportReport();

        Assert.True(await Library.OpenAsync(items[1].Id));

        Assert.True(Pages.IsImportReportShown);
        Assert.True(Get<SelectionModel>().IsSelected(items[1].Id));
        Assert.False(Get<SelectionModel>().IsSelected(items[0].Id));
        Assert.Equal(string.Empty, Get<SearchBarViewModel>().Text);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AFileThatIsGone_IsNotFound(bool open) => TestApp.RunAsync(async () =>
    {
        await ShowLibraryAsync();
        Pages.ShowImportReport();
        var gone = new Id<MediaItem>(Guid.CreateVersion7());

        var found = open ? await Library.OpenAsync(gone) : await Library.ShowAsync(gone);

        Assert.False(found);
        Assert.Equal(open, Pages.IsImportReportShown);
    });

    private NavigationEntry Entry(string key) =>
        Get<NavigationPanelViewModel>().Sections.SelectMany(section => section.Entries).Single(entry => entry.Key == key);

    // Three items, the first a favorite, with the navigation filled and a stand-in where the grid's page is.
    private async Task<IReadOnlyList<MediaItem>> ShowLibraryAsync()
    {
        var items = await bed.AddItemsAsync(3, (index, item) =>
        {
            if (index == 0)
            {
                item.SetFavorite(true, ImportReportTestBed.T0);
            }
        });
        Regions.Browser = grid;
        await Get<NavigationPanelViewModel>().ActivateAsync();
        await TestWait.UntilAsync(() => Get<NavigationPanelViewModel>().Sections.Count > 0, () => "the navigation");
        return items;
    }

    private sealed class StubPage : ViewModelBase;
}
