using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.ViewModels.Import;
using MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;
using Outcome = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.PackageMatchOutcome;

namespace MediaFileClassifier.Ui.Tests.Import;

/// <summary>The Unmatched tab: reasons, filters, the copied and saved list, and reviewing a skipped item again.</summary>
public sealed class UnmatchedTabViewModelTests : IAsyncLifetime
{
    private ImportReportTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await ImportReportTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public Task Rows_SayWhyEachHasNoFile_AndTheFilterNarrowsThem() => TestApp.RunAsync(async () =>
    {
        var page = await OpenAsync();
        var tab = page.Unmatched;

        Assert.Equal("3 items in the package have no file in your library", tab.Header);
        Assert.Equal(
            [("IMG_0001.jpg", "Not found", false), ("IMG_0002.jpg", "Its folder isn't in this library", false), ("IMG_0003.jpg", "You skipped it", true)],
            tab.Rows.Cast<UnmatchedRowViewModel>().Select(row => (row.Name, row.Reason, row.IsSkipped)));
        Assert.Equal("Photos\\2024", ((UnmatchedRowViewModel)tab.Rows[0]).Folder);

        tab.Filter = tab.Filters.Single(filter => filter.Skipped);
        await TestWait.UntilAsync(() => tab.Rows is [UnmatchedRowViewModel { IsSkipped: true }], () => $"the skipped item; {tab.Rows.Count} rows");
    });

    [Fact]
    public Task Filter_ThatShowsNothing_SaysSo_AndOneItemIsWrittenInTheSingular() => TestApp.RunAsync(async () =>
    {
        await bed.ReplaceAsync([ImportReportTestBed.Item(1, Outcome.Unmatched) with { Reason = PackageUnmatchedReason.NotFound }]);
        var page = await bed.OpenAsync();
        await SelectAsync(page, 1);

        page.Unmatched.Filter = page.Unmatched.Filters.Single(filter => filter.Skipped);

        await TestWait.UntilAsync(() => page.Unmatched.NoMatches.Length > 0, () => "the empty text");
        Assert.Equal("No items match this filter.", page.Unmatched.NoMatches);
        Assert.Equal("1 item in the package has no file in your library", page.Unmatched.Header);
    });

    [Fact]
    public Task CopyList_TakesEveryItemOfTheFilter_NotOnlyThePage() => TestApp.RunAsync(async () =>
    {
        var items = Enumerable.Range(1, 51).Select(number => ImportReportTestBed.Item(number, Outcome.Unmatched)).ToList();
        await bed.ReplaceAsync(items);
        var page = await bed.OpenAsync();
        await SelectAsync(page, 50);

        await page.Unmatched.CopyListCommand.ExecuteAsync(null);

        var lines = bed.Clipboard.Text!.TrimEnd().Split(Environment.NewLine);
        Assert.Equal(52, lines.Length);
        Assert.Equal("File name\tFolder in the package\tSize\tReason", lines[0]);
        Assert.Equal("List copied.", page.Message);
    });

    [Fact]
    public Task Load_ThatALaterOneOvertook_LeavesTheListTheLaterOneShows() => TestApp.RunAsync(async () =>
    {
        var items = Enumerable.Range(1, 51).Select(number => ImportReportTestBed.Item(number, Outcome.Unmatched) with { Reason = PackageUnmatchedReason.NotFound }).ToList();
        await bed.ReplaceAsync(items);
        var page = await bed.OpenAsync();
        await SelectAsync(page, 50);
        var tab = page.Unmatched;
        tab.Filter = tab.Filters.Single(filter => filter.Reason == PackageUnmatchedReason.NotFound);
        await tab.LoadAsync();
        var hold = bed.HoldCount(filter => filter.Reason == PackageUnmatchedReason.NotFound);
        var older = tab.LoadAsync();
        await hold.Reached;

        tab.Filter = tab.Filters.Single(filter => filter.Skipped);
        await TestWait.UntilAsync(() => tab.NoMatches.Length > 0, () => "the empty text");
        hold.Release();
        await older;
        await tab.CopyListCommand.ExecuteAsync(null);

        Assert.Equal(1, tab.Pager.PageCount);
        Assert.Single(bed.Clipboard.Text!.TrimEnd().Split(Environment.NewLine));
    });

    [Fact]
    public Task SaveList_WritesACsvOfTheFilter() => TestApp.RunAsync(async () =>
    {
        using var folder = new TemporaryFolder();
        bed.Files.SavePath = folder.Combine("list.csv");
        var page = await OpenAsync();

        await page.Unmatched.SaveListCommand.ExecuteAsync(null);

        var lines = await File.ReadAllLinesAsync(bed.Files.SavePath, Token);
        Assert.Equal(4, lines.Length);
        Assert.Contains("IMG_0001.jpg", lines[1], StringComparison.Ordinal);
        Assert.Equal(string.Empty, page.Message);
    });

    [Fact]
    public Task SaveList_Cancelled_WritesNothing_AndAFailureIsSaid() => TestApp.RunAsync(async () =>
    {
        using var folder = new TemporaryFolder();
        var page = await OpenAsync();

        await page.Unmatched.SaveListCommand.ExecuteAsync(null);
        Assert.Equal(string.Empty, page.Message);

        // A folder can't be written as a file.
        bed.Files.SavePath = folder.Path;
        await page.Unmatched.SaveListCommand.ExecuteAsync(null);

        Assert.Equal(("Couldn't save the list.", true), (page.Message, page.IsProblem));
    });

    [Fact]
    public Task ReviewAgain_SendsNoDecisionForASkippedItemOnly() => TestApp.RunAsync(async () =>
    {
        var page = await OpenAsync();
        var rows = page.Unmatched.Rows.Cast<UnmatchedRowViewModel>().ToList();

        await page.Unmatched.ReviewAgainCommand.ExecuteAsync(rows[0]);
        Assert.Empty(bed.Sender.Commands);

        await page.Unmatched.ReviewAgainCommand.ExecuteAsync(rows[2]);

        var command = Assert.IsType<DecidePackageMatchesCommand>(Assert.Single(bed.Sender.Commands));
        Assert.Equal((PackageItemDecision.None, rows[2].PackageItemId), (command.Decision, Assert.Single(command.PackageItemIds)));
    });

    private async Task<ImportReportViewModel> OpenAsync()
    {
        var missing = ImportReportTestBed.Item(1, Outcome.Unmatched) with { Reason = PackageUnmatchedReason.NotFound };
        var folder = ImportReportTestBed.Item(2, Outcome.Unmatched) with { Reason = PackageUnmatchedReason.FolderNotInLibrary };
        var skipped = ImportReportTestBed.Item(3, Outcome.NeedsReview, PackageMatchKind.LookAlike, 90);
        await bed.ReplaceAsync([missing, folder, skipped]);
        await bed.Library.ImportReport.DecideItemsAsync([skipped.PackageItemId], PackageItemDecision.Skip, ImportReportTestBed.T0, cancellationToken: Token);
        var page = await bed.OpenAsync();
        await SelectAsync(page, 3);
        return page;
    }

    private static async Task SelectAsync(ImportReportViewModel page, int rows)
    {
        page.SelectedTab = (int)ImportReportTab.Unmatched;
        await ImportReportTestBed.WaitForRowsAsync(page.Unmatched, rows);
    }
}
