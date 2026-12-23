using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.ViewModels.Import;
using Outcome = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.PackageMatchOutcome;

namespace MediaFileClassifier.Ui.Tests.Import;

/// <summary>The Matched tab: counts by kind of match, the item list, its chips and what it opens.</summary>
public sealed class MatchedTabViewModelTests : IAsyncLifetime
{
    private ImportReportTestBed bed = null!;

    public async ValueTask InitializeAsync() => bed = await ImportReportTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public Task Summary_CountsByKindOfMatch_AndTheListWaitsForShowItems() => TestApp.RunAsync(async () =>
    {
        var targets = await bed.AddItemsAsync(1);
        var items = new[]
        {
            ImportReportTestBed.Item(1, Outcome.Matched, PackageMatchKind.SameId),
            ImportReportTestBed.Item(2, Outcome.Matched, PackageMatchKind.ContentHash),
            ImportReportTestBed.Item(3, Outcome.Matched, PackageMatchKind.ContentHash),
            ImportReportTestBed.Item(4, Outcome.Matched, PackageMatchKind.Fingerprint),
        };
        await bed.ReplaceAsync(items, [.. items.Select(item => ImportReportTestBed.Match(item, targets[0]))]);

        var page = await bed.OpenAsync();

        Assert.Equal(
            [("Same item ID", "1"), ("File content", "2"), ("Fingerprint", "1")],
            page.Matched.Summary.Select(row => (row.MatchedBy, row.Count)));
        Assert.Equal("Show items (4)", page.Matched.ShowItemsText);
        Assert.Empty(page.Matched.Rows);
        Assert.Equal(string.Empty, page.Matched.NoMatches);
    });

    [Fact]
    public Task Load_ThatALaterOneOvertook_LeavesThePagerOfTheLaterOne() => TestApp.RunAsync(async () =>
    {
        var targets = await bed.AddItemsAsync(1);
        var items = Enumerable.Range(1, 51).Select(number => ImportReportTestBed.Item(number, Outcome.Matched, PackageMatchKind.SameId)).ToList();
        await bed.ReplaceAsync(items, [.. items.Select(item => ImportReportTestBed.Match(item, targets[0]))]);
        var page = await bed.OpenAsync();
        var tab = page.Matched;
        tab.ShowsUnchanged = true;
        tab.IsListShown = true;
        await tab.LoadAsync();
        var hold = bed.HoldCount(filter => filter.Changed == false);
        var older = tab.LoadAsync();
        await hold.Reached;

        tab.ShowsChanged = true;
        await TestWait.UntilAsync(() => tab.NoMatches.Length > 0, () => "the empty text");
        hold.Release();
        await older;

        Assert.Equal(1, tab.Pager.PageCount);
        Assert.Empty(tab.Rows);
    });

    [Fact]
    public Task Summary_AddsTheConfirmedLookAlikes() => TestApp.RunAsync(async () =>
    {
        var targets = await bed.AddItemsAsync(1);
        var item = ImportReportTestBed.Item(1, Outcome.NeedsReview, PackageMatchKind.LookAlike, 90);
        await bed.ReplaceAsync([item], [ImportReportTestBed.Match(item, targets[0])]);
        await bed.Library.ImportReport.DecideItemsAsync([item.PackageItemId], PackageItemDecision.Merge, ImportReportTestBed.T0, cancellationToken: TestContext.Current.CancellationToken);

        var page = await bed.OpenAsync();

        var row = page.Matched.Summary[^1];
        Assert.Equal(("Look-alike (confirmed)", "1", "Merged after you confirmed"), (row.MatchedBy, row.Count, row.What));
    });

    [Fact]
    public Task Items_ShowChipsForWhatChanged_AndTheUnchangedOnesUnderTheOtherFilter() => TestApp.RunAsync(async () =>
    {
        var targets = await bed.AddItemsAsync(3);
        var changed = ImportReportTestBed.Item(1, Outcome.Matched, PackageMatchKind.SameId);
        var other = ImportReportTestBed.Item(2, Outcome.Matched, PackageMatchKind.SameId);
        var same = ImportReportTestBed.Item(3, Outcome.Matched, PackageMatchKind.SameId);
        await bed.ReplaceAsync(
            [changed, other, same],
            [
                ImportReportTestBed.Match(changed, targets[0]) with
                {
                    Changes = PackageItemChangeKinds.Tags | PackageItemChangeKinds.UserValues | PackageItemChangeKinds.Favorite | PackageItemChangeKinds.AiResults | PackageItemChangeKinds.ReviewStatus,
                    TagsAdded = 2,
                    CollectionsAdded = 1,
                    Fields = [DescriptiveField.Title],
                },
                ImportReportTestBed.Match(changed, targets[1], rank: 1),
                ImportReportTestBed.Match(other, targets[1]) with { Changes = PackageItemChangeKinds.Tags },
                ImportReportTestBed.Match(same, targets[2]),
            ]);
        var page = await bed.OpenAsync();

        page.Matched.IsListShown = true;
        await ImportReportTestBed.WaitForRowsAsync(page.Matched, 2);

        var rows = page.Matched.Rows.Cast<MatchedRowViewModel>().ToDictionary(row => row.ItemId!.Value);
        var first = rows[targets[0].Id];
        Assert.Equal(("i000.jpg and 1 more", "photos"), (first.Name, first.Folder));
        Assert.Equal(["Tags +2", "Title", "Favorite", "Collections +1", "AI results", "Review status"], first.Chips);
        Assert.Equal(["Tags"], rows[targets[1].Id].Chips);

        page.Matched.ShowsUnchanged = true;
        await TestWait.UntilAsync(
            () => page.Matched.Rows is [MatchedRowViewModel { IsUnchanged: true }],
            () => $"the unchanged item; {page.Matched.Rows.Count} rows");
        Assert.False(page.Matched.ShowsChanged);
    });

    [Theory]
    [InlineData(false, false, "The import didn't change any matched item.")]
    [InlineData(false, true, "The import didn't change any matched item. Values you took on Conflicts aren't listed here.")]
    [InlineData(true, false, "No items match this filter.")]
    public Task Items_WhenTheFilterShowsNothing_SayWhy(bool unchanged, bool conflicted, string text) => TestApp.RunAsync(async () =>
    {
        var targets = await bed.AddItemsAsync(1);
        var item = ImportReportTestBed.Item(1, Outcome.Matched, PackageMatchKind.SameId);
        var changes = unchanged ? PackageItemChangeKinds.Favorite : PackageItemChangeKinds.None;
        PackageImportConflict[] conflicts = conflicted
            ? [new() { PackageItemId = item.PackageItemId, ItemId = targets[0].Id, Kind = PackageConflictKind.Favorite, IncomingFlag = true }]
            : [];
        await bed.ReplaceAsync([item], [ImportReportTestBed.Match(item, targets[0]) with { Changes = changes }], conflicts);
        var page = await bed.OpenAsync();

        page.Matched.ShowsUnchanged = unchanged;
        page.Matched.IsListShown = true;

        await TestWait.UntilAsync(() => page.Matched.NoMatches.Length > 0, () => "the empty text");
        Assert.Equal(text, page.Matched.NoMatches);
    });

    [Fact]
    public Task Items_ComeFiftyAPage_AndSelectTakesThePageShown() => TestApp.RunAsync(async () =>
    {
        var targets = await bed.AddItemsAsync(51);
        var items = Enumerable.Range(0, 51).Select(index => ImportReportTestBed.Item(index + 1, Outcome.Matched, PackageMatchKind.SameId)).ToList();
        await bed.ReplaceAsync(items, [.. items.Select((item, index) => ImportReportTestBed.Match(item, targets[index]) with { Changes = PackageItemChangeKinds.Favorite })]);
        var page = await bed.OpenAsync();
        page.Matched.IsListShown = true;
        await ImportReportTestBed.WaitForRowsAsync(page.Matched, 50);

        await page.Matched.Pager.NextCommand.ExecuteAsync(null);
        await ImportReportTestBed.WaitForRowsAsync(page.Matched, 1);
        await page.Matched.SelectInLibraryCommand.ExecuteAsync(null);
        await page.Matched.ShowInLibraryCommand.ExecuteAsync((MatchedRowViewModel)page.Matched.Rows[0]);

        var shown = ((MatchedRowViewModel)page.Matched.Rows[0]).ItemId!.Value;
        Assert.Equal([shown], Assert.Single(bed.LibraryView.Selected));
        Assert.Equal([shown], bed.LibraryView.Shown);
    });

    [Fact]
    public Task Item_WhoseLibraryFileIsGone_HasNothingToShowOrSelect() => TestApp.RunAsync(async () =>
    {
        var item = ImportReportTestBed.Item(1, Outcome.Matched, PackageMatchKind.SameId);
        await bed.ReplaceAsync(
            [item],
            [new PackageImportMatch { PackageItemId = item.PackageItemId, ItemId = new(Guid.CreateVersion7()), Rank = 0, Changes = PackageItemChangeKinds.Favorite }]);
        var page = await bed.OpenAsync();
        page.Matched.IsListShown = true;
        await ImportReportTestBed.WaitForRowsAsync(page.Matched, 1);
        var row = (MatchedRowViewModel)page.Matched.Rows[0];

        await page.Matched.ShowInLibraryCommand.ExecuteAsync(row);
        await page.Matched.SelectInLibraryCommand.ExecuteAsync(null);

        Assert.Equal(("IMG_0001.jpg", "Not in this library any more"), (row.Name, row.Folder));
        Assert.Empty(bed.LibraryView.Shown);
        Assert.Empty(bed.LibraryView.Selected);
    });
}
