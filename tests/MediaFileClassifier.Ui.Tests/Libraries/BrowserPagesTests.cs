using Avalonia.Threading;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.Ui.ViewModels.Review;
using MediaFileClassifier.Ui.ViewModels.Tags;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Libraries;

/// <summary>
/// Switching the pages that take the media browser's place (MFC-1242), with the app's services and no open library.
/// </summary>
public sealed class BrowserPagesTests : IAsyncDisposable
{
    private readonly TestServices app = TestServices.Build(fullStack: true);
    private readonly StubBrowser grid = new();

    /// <summary>
    /// Gets every pair of different pages.
    /// </summary>
    public static TheoryData<string, string> Pairs
    {
        get
        {
            string[] names = ["review", "duplicates", "report", "tags", "dashboard"];
            var pairs = new TheoryData<string, string>();
            foreach (var from in names)
            {
                foreach (var to in names.Where(name => name != from))
                {
                    pairs.Add(from, to);
                }
            }

            return pairs;
        }
    }

    private BrowserPages Pages => app.Services.GetRequiredService<BrowserPages>();

    private ShellRegions Regions => app.Services.GetRequiredService<ShellRegions>();

    [Theory]
    [MemberData(nameof(Pairs))]
    public Task APage_TakesTheOthersPlace_AndTheBrowserComesBack(string from, string to) => TestApp.RunAsync(() =>
    {
        Regions.Browser = grid;
        Show(from);
        Assert.Equal(from, Shown());

        Show(to);
        Assert.Equal(to, Shown());

        // Showing it again changes nothing.
        Show(to);
        Assert.Equal(to, Shown());

        Pages.ShowBrowser();
        Assert.Same(grid, Regions.Browser);

        Pages.ShowBrowser();
        Assert.Same(grid, Regions.Browser);
    });

    [Theory]
    [InlineData("review")]
    [InlineData("duplicates")]
    [InlineData("report")]
    [InlineData("dashboard")]
    public Task LeavingATagsPage_ResetsItsTab(string to) => TestApp.RunAsync(() =>
    {
        Regions.Browser = grid;
        Pages.ShowTags();
        var tags = app.Services.GetRequiredService<TagsViewModel>();
        tags.SelectedTab = TagPageTab.Rules;

        Show(to);

        Assert.Equal(TagPageTab.Tags, tags.SelectedTab);
    });

    [Theory]
    [InlineData("review")]
    [InlineData("duplicates")]
    [InlineData("report")]
    [InlineData("tags")]
    [InlineData("dashboard")]
    public Task ClosingAComparison_BringsBackThePageItCovered(string page) => TestApp.RunAsync(async () =>
    {
        Regions.Browser = grid;
        Show(page);

        Pages.ShowRunComparison(Id<MediaItem>.New());
        var comparison = Assert.IsType<RunComparisonViewModel>(Regions.Browser);
        Assert.True(Pages.IsRunComparisonShown);
        await comparison.CloseCommand.ExecuteAsync(null);

        Assert.Equal(page, Shown());
        Pages.ShowBrowser();
        Assert.Same(grid, Regions.Browser);
    });

    [Fact]
    public Task AComparison_IsLeftForAnotherPage_AndForAnotherComparison() => TestApp.RunAsync(() =>
    {
        var closed = 0;
        Pages.RunComparisonClosed += (_, _) => closed++;
        Regions.Browser = grid;
        Pages.ShowTags();
        Pages.ShowRunComparison(Id<MediaItem>.New());
        var first = Regions.Browser;

        Pages.ShowRunComparison(Id<MediaItem>.New());
        Assert.IsType<RunComparisonViewModel>(Regions.Browser);
        Assert.NotSame(first, Regions.Browser);
        Assert.Equal(1, closed);

        Pages.ShowDuplicates();
        Assert.Equal("duplicates", Shown());
        Assert.Equal(2, closed);

        Pages.ShowBrowser();
        Assert.Same(grid, Regions.Browser);
    });

    [Theory]
    [InlineData("review")]
    [InlineData("duplicates")]
    [InlineData("report")]
    [InlineData("tags")]
    [InlineData("dashboard")]
    public Task ALibraryChange_PutsTheBrowserBack(string page) => TestApp.RunAsync(() =>
    {
        Regions.Browser = grid;
        Show(page);
        Pages.ShowRunComparison(Id<MediaItem>.New());

        Pages.CloseForLibraryChange();

        Assert.Same(grid, Regions.Browser);
    });

    // The report has no entry in the panel, so the entry of the browser's scope is highlighted over it.
    [Theory]
    [InlineData("tags", LibraryNavigation.TagsKey, LibraryNavigation.TagsKey)]
    [InlineData("dashboard", LibraryNavigation.DashboardKey, LibraryNavigation.DashboardKey)]
    [InlineData("review", LibraryNavigation.PendingReviewKey, LibraryNavigation.PendingReviewKey)]
    [InlineData("duplicates", LibraryNavigation.DuplicatesKey, LibraryNavigation.DuplicatesKey)]
    [InlineData("report", LibraryNavigation.TagsKey, LibraryNavigation.AllMediaKey)]
    public Task ClosingAComparison_KeepsTheEntryOfAPageThatHasOne(string page, string selected, string expected) => TestApp.RunAsync(async () =>
    {
        var panel = app.Services.GetRequiredService<NavigationPanelViewModel>();
        Regions.Browser = grid;
        panel.HighlightEntry(LibraryNavigation.SectionKey, selected);
        Show(page);
        Pages.ShowRunComparison(Id<MediaItem>.New());

        await ((RunComparisonViewModel)Regions.Browser!).CloseCommand.ExecuteAsync(null);

        Assert.Equal(expected, panel.SelectedEntry?.Key);
    });

    public ValueTask DisposeAsync() => app.DisposeAsync();

    private void Show(string page)
    {
        switch (page)
        {
            case "review":
                Pages.ShowReview();
                break;
            case "duplicates":
                Pages.ShowDuplicates();
                break;
            case "report":
                Pages.ShowImportReport();
                break;
            case "dashboard":
                Pages.ShowDashboard();
                break;
            default:
                Pages.ShowTags();
                break;
        }

        Dispatcher.UIThread.RunJobs();
    }

    // The only page the flags name, so a page left behind shows up as two.
    private string Shown() => string.Join(
        "+",
        new[]
        {
            (Name: "review", Is: Pages.IsReviewShown),
            (Name: "duplicates", Is: Pages.IsDuplicatesShown),
            (Name: "report", Is: Pages.IsImportReportShown),
            (Name: "tags", Is: Pages.IsTagsShown),
            (Name: "dashboard", Is: Pages.IsDashboardShown),
        }.Where(page => page.Is).Select(page => page.Name));

    private sealed class StubBrowser : ViewModelBase;
}
