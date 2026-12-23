using System.Data.Common;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.ViewModels.Import;
using MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;
using Outcome = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.PackageMatchOutcome;

namespace MediaFileClassifier.Ui.Tests.Import;

/// <summary>The Report page of the last metadata import: header, tabs, messages and the footer's details.</summary>
public sealed class ImportReportViewModelTests : IAsyncLifetime
{
    private ImportReportTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await ImportReportTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Change_TheLibraryDatabaseRefuses_SaysSoAndCanBeTriedAgain(bool wrapped) => TestApp.RunAsync(async () =>
    {
        var page = await bed.OpenAsync();
        Exception failure = new RefusedByDatabase();

        await page.RunAsync(() => Task.FromException(wrapped ? new InvalidDataException("An error occurred while saving.", failure) : failure));

        Assert.Equal("The library isn't available.", page.Message);
        Assert.False(page.IsBusy);
    });

    [Fact]
    public Task Rows_TheLibraryDatabaseCantGive_SaySo() => TestApp.RunAsync(async () =>
    {
        await bed.ReplaceAsync([ImportReportTestBed.Item(1, Outcome.NeedsReview, PackageMatchKind.NameAndMetadata)]);
        bed.Sender.DetailsFailure = new RefusedByDatabase();

        var page = await bed.OpenAsync();
        await TestWait.UntilAsync(() => page.Message.Length > 0, () => "the message");

        Assert.Equal("The library isn't available.", page.Message);
        Assert.Empty(page.Review.Rows);

        // The next read that works takes the message away.
        bed.Sender.DetailsFailure = null;
        await page.Review.LoadAsync();

        Assert.Single(page.Review.Rows);
        Assert.Equal(string.Empty, page.Message);
    });

    [Fact]
    public Task Activate_WithoutAReport_ShowsNone() => TestApp.RunAsync(async () =>
    {
        var page = await bed.OpenAsync();

        Assert.False(page.HasReport);
        Assert.Empty(page.Footer);
    });

    [Fact]
    public Task Activate_ShowsTheCounts_AndWritesOneInTheSingular() => TestApp.RunAsync(async () =>
    {
        var targets = await bed.AddItemsAsync(1);
        var matched = ImportReportTestBed.Item(1, Outcome.Matched, PackageMatchKind.SameId);
        var review = ImportReportTestBed.Item(2, Outcome.NeedsReview, PackageMatchKind.LookAlike, 90);
        var lost = ImportReportTestBed.Item(3, Outcome.Unmatched);
        await bed.ReplaceAsync(
            [matched, review, lost],
            [ImportReportTestBed.Match(matched, targets[0]), ImportReportTestBed.Match(review, targets[0])],
            [new PackageImportConflict { PackageItemId = matched.PackageItemId, ItemId = targets[0].Id, Kind = PackageConflictKind.Favorite }]);

        var page = await bed.OpenAsync();

        Assert.True(page.HasReport);
        Assert.StartsWith("Metadata import · Photos.mfcpkg · ", page.Title, StringComparison.Ordinal);
        Assert.Equal("1 of 3 items matched · 1 needs your review · 1 unmatched · 1 conflict", page.Summary);
        Assert.Equal(("Matched 1", "Needs review 1", "Unmatched 1", "Conflicts 1"), (page.MatchedHeader, page.ReviewHeader, page.UnmatchedHeader, page.ConflictsHeader));
        Assert.Equal((1, 1, 1), (page.MatchedShare.Value, page.ReviewShare.Value, page.UnmatchedShare.Value));
    });

    [Theory]
    [InlineData(PackageImportTab.Unmatched)]
    [InlineData(PackageImportTab.NeedsReview)]
    public Task Open_ReadsNoTabThatIsNotShown(PackageImportTab hidden) => TestApp.RunAsync(async () =>
    {
        await bed.ReplaceAsync([ImportReportTestBed.Item(1, PackageMatchOutcome.Unmatched)]);
        var read = bed.HoldCount(filter => filter.Tab == hidden);

        var page = await bed.OpenAsync();

        // Rows read ahead would be replaced, with the focus on one of them, once the user opens the tab (MFC-1206).
        Assert.Equal((int)ImportReportTab.Matched, page.SelectedTab);
        Assert.False(read.Taken);
    });

    [Theory]
    [InlineData(true, 13, true)]
    [InlineData(true, 15, false)]
    [InlineData(false, 1, false)]
    public Task Activate_OffersUndoUntilItExpires(bool hasBackup, int daysAfter, bool expected) => TestApp.RunAsync(async () =>
    {
        bed.HasBackup = hasBackup;
        bed.Now = ImportReportTestBed.T0.AddDays(daysAfter);
        await bed.ReplaceAsync([ImportReportTestBed.Item(1, Outcome.Unmatched)]);

        var page = await bed.OpenAsync();

        Assert.Equal(expected, page.IsUndoAvailable);
        Assert.Equal(expected ? null : "The backup for this import was removed after 14 days or by a later import.", page.UndoUnavailableReason);
    });

    [Fact]
    public Task Activate_WithOneItemInThePackage_SaysOneItem() => TestApp.RunAsync(async () =>
    {
        await bed.ReplaceAsync([ImportReportTestBed.Item(1, Outcome.Unmatched)]);

        var page = await bed.OpenAsync();

        Assert.Equal("0 of 1 item matched · 0 need your review · 1 unmatched · 0 conflicts", page.Summary);
    });

    [Theory]
    [InlineData(1, 1, ImportReportTab.Review)]
    [InlineData(0, 1, ImportReportTab.Conflicts)]
    [InlineData(0, 0, ImportReportTab.Matched)]
    public Task Activate_StartsOnTheTabThatNeedsAttention(int reviews, int conflicts, ImportReportTab expected) => TestApp.RunAsync(async () =>
    {
        var targets = await bed.AddItemsAsync(1);
        var matched = ImportReportTestBed.Item(1, Outcome.Matched, PackageMatchKind.SameId);
        var items = new List<PackageImportItem> { matched };
        var matches = new List<PackageImportMatch> { ImportReportTestBed.Match(matched, targets[0]) };
        if (reviews > 0)
        {
            var review = ImportReportTestBed.Item(2, Outcome.NeedsReview, PackageMatchKind.LookAlike, 90);
            items.Add(review);
            matches.Add(ImportReportTestBed.Match(review, targets[0]));
        }

        await bed.ReplaceAsync(
            items,
            matches,
            conflicts > 0 ? [new PackageImportConflict { PackageItemId = matched.PackageItemId, ItemId = targets[0].Id, Kind = PackageConflictKind.Favorite }] : []);

        var page = await bed.OpenAsync();

        Assert.Equal((int)expected, page.SelectedTab);
    });

    [Fact]
    public Task Activate_AnotherImport_DropsPicksMessageAndOpenDetails_TheSameOneKeepsThem() => TestApp.RunAsync(async () =>
    {
        var (package, targets) = await bed.ReviewReportAsync(1);
        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 1);
        ((ReviewRowViewModel)page.Review.Rows[0]).IsMerge = true;
        page.ShowMessage("Kept", isProblem: false);
        page.IsFooterOpen = true;

        await bed.OpenAsync();

        Assert.Equal(("Kept", true, "Apply 1 decision"), (page.Message, page.IsFooterOpen, page.Review.ApplyText));

        page.Deactivate();
        await bed.ReplaceAsync(package, [ImportReportTestBed.Match(package[0], targets[0])]);
        await bed.OpenAsync();

        Assert.Equal((string.Empty, false, "Apply 0 decisions"), (page.Message, page.IsFooterOpen, page.Review.ApplyText));
    });

    [Fact]
    public Task StoreChange_ReadsAgain_UntilThePageIsDeactivated() => TestApp.RunAsync(async () =>
    {
        var (package, _) = await bed.ReviewReportAsync(2);
        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 2);

        await bed.Library.ImportReport.DecideItemsAsync([package[0].PackageItemId], PackageItemDecision.Skip, ImportReportTestBed.T0, cancellationToken: Token);

        await TestWait.UntilAsync(() => page.ReviewHeader == "Needs review 1" && page.Review.Rows.Count == 1, () => $"the change to be read; {page.ReviewHeader}");

        page.Deactivate();
        Assert.Empty(page.Review.Rows);
        await bed.Library.ImportReport.DecideItemsAsync([package[1].PackageItemId], PackageItemDecision.Skip, ImportReportTestBed.T0, cancellationToken: Token);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Empty(page.Review.Rows);
        Assert.Equal("Needs review 1", page.ReviewHeader);
    });

    [Theory]
    [InlineData(PackageResolveOutcome.Done, null)]
    [InlineData(PackageResolveOutcome.Unavailable, "The library isn't available.")]
    [InlineData(PackageResolveOutcome.ImportRunning, "An import is running. Try again when it is done.")]
    [InlineData(PackageResolveOutcome.NoReport, "This report was replaced or removed.")]
    [InlineData(PackageResolveOutcome.PackageCopyMissing, "The copy of the package is missing. Import the package again. Skip still works.")]
    [InlineData(PackageResolveOutcome.PackageCopyChanged, "The copy of the package changed. Import the package again. Skip still works.")]
    [InlineData(PackageResolveOutcome.ItemGone, "Some files are no longer in the library. The list was refreshed.")]
    [InlineData(PackageResolveOutcome.UnknownChoice, "The list changed. It was refreshed.")]
    [InlineData(PackageResolveOutcome.DecisionNotStored, "Your library changed, but the report couldn't record it.")]
    public Task ShowResult_SaysWhyAResolveDidNotGoThrough(PackageResolveOutcome outcome, string? message) => TestApp.RunAsync(() =>
    {
        var page = bed.Page;

        var done = page.ShowResult(new PackageResolveResult(outcome));

        Assert.Equal(message is null, done);
        Assert.Equal((message ?? string.Empty, message is not null), (page.Message, page.IsProblem));
    });

    [Theory]
    [InlineData(PackageResolveOutcome.PackageCopyMissing, "The copy of the package is missing. Import the package again. Skip still works.")]
    [InlineData(PackageResolveOutcome.PackageCopyChanged, "The copy of the package changed. Import the package again. Skip still works.")]
    [InlineData(PackageResolveOutcome.ImportRunning, "")]
    [InlineData(PackageResolveOutcome.Done, "")]
    public Task Review_WhenThePackageCopyCannotBeRead_SaysSo(PackageResolveOutcome outcome, string message) => TestApp.RunAsync(async () =>
    {
        await bed.ReviewReportAsync(1);
        bed.Sender.DetailsOutcome = outcome;

        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 1);

        Assert.Equal(message, page.Message);
    });

    [Fact]
    public Task RunAsync_RunsOneActionAtATime_AndReportsAFailure() => TestApp.RunAsync(async () =>
    {
        var page = bed.Page;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = false;

        var first = page.RunAsync(async () =>
        {
            await release.Task;
            throw new IOException("disk");
        });
        Assert.True(page.IsBusy);
        await page.RunAsync(() =>
        {
            second = true;
            return Task.CompletedTask;
        });
        release.SetResult();
        await first;

        Assert.False(second);
        Assert.False(page.IsBusy);
        Assert.Equal(("The library isn't available.", true), (page.Message, page.IsProblem));
    });

    [Fact]
    public Task Buttons_CallWhatTheyAreGiven() => TestApp.RunAsync(() =>
    {
        var page = bed.Page;
        var calls = new List<string>();
        Assert.False(page.CanUndo);
        page.Undo = () => calls.Add("undo");
        page.OpenQueue = () => calls.Add("queue");
        page.OpenModels = () => calls.Add("models");

        page.UndoImportCommand.Execute(null);
        page.OpenProcessingQueueCommand.Execute(null);
        page.OpenAiModelsCommand.Execute(null);
        page.BackCommand.Execute(null);

        Assert.True(page.CanUndo);
        Assert.Equal(["undo", "queue", "models"], calls);
        Assert.Equal(1, bed.LibraryView.Closed);
    });

    [Fact]
    public Task Footer_SaysWhatWasMergedKeptAndSkipped_InTheSingular() => TestApp.RunAsync(async () =>
    {
        var targets = await bed.AddItemsAsync(1);
        var matched = ImportReportTestBed.Item(1, Outcome.Matched, PackageMatchKind.SameId);
        await bed.ReplaceAsync(
            [matched],
            [ImportReportTestBed.Match(matched, targets[0]) with { Changes = PackageItemChangeKinds.ReturnedToReview }],
            summary: new PackageImportSummary
            {
                SkippedRows = 1,
                PackageEmbeddingCount = 1,
                LibraryData = new PackageLibraryDataResult { CollectionsMatched = 1, SavedSearchesAdded = 1, SavedSearchesKept = 1, SavedSearchesWithDroppedFilters = 2 },
            });

        var page = await bed.OpenAsync();

        Assert.Equal(
            [
                "1 collection and 1 saved search merged",
                "1 saved search kept your version",
                "Saved searches whose folder isn't in this library, so its folder filter was dropped: 2",
                "1 row of a newer kind was skipped. Update the app to import it.",
                "1 item went back to Unreviewed",
            ],
            page.Footer);
        Assert.False(page.ShowsOpenQueue || page.ShowsOpenModels);
    });

    public static TheoryData<string, PackageImportSummary, string[], bool, bool> EmbeddingCases => new()
    {
        {
            "imported, one of another model",
            new() { EmbeddedCount = 3, ImportedModels = ["clip 1", "other 2"], SearchModel = "clip 1", PackageEmbeddingCount = 3 },
            ["Embeddings imported for 3 items.", "Embeddings of other 2 were imported. Search uses clip 1."],
            false, false
        },
        {
            "imported, only the search model",
            new() { EmbeddedCount = 1, ImportedModels = ["clip 1"], SearchModel = "clip 1", PackageEmbeddingCount = 1 },
            ["Embeddings imported for 1 item."],
            false, false
        },
        {
            "imported, no search model and nothing waiting",
            new() { EmbeddedCount = 2, ImportedModels = ["other 2"], PackageEmbeddingCount = 2 },
            ["Embeddings imported for 2 items."],
            false, false
        },
        {
            "no search model and no embeddings in the package",
            new(),
            ["No search model is installed, so embeddings can't be made. Install one in Settings › AI & Models; the items will be queued then."],
            false, true
        },
        {
            "no search model, items waiting",
            new() { QueuedToEmbed = 5 },
            ["No search model is installed, so embeddings can't be made. Install one in Settings › AI & Models; the items will be queued then."],
            false, true
        },
        {
            "no search model, unavailable models",
            new() { UnavailableModels = ["big 2"], PackageEmbeddingCount = 4 },
            ["No search model is installed, so embeddings can't be made. Install one in Settings › AI & Models; the items will be queued then."],
            false, true
        },
        {
            "unavailable models queued",
            new() { SearchModel = "clip 1", UnavailableModels = ["big 2", "huge 3"], QueuedToEmbed = 4, PackageEmbeddingCount = 4 },
            ["big 2, huge 3 isn't available on this computer. 4 items are queued to get new embeddings with clip 1."],
            true, false
        },
        {
            "one item queued for an unavailable model",
            new() { SearchModel = "clip 1", UnavailableModels = ["big 2"], QueuedToEmbed = 1, PackageEmbeddingCount = 1 },
            ["big 2 isn't available on this computer. 1 item is queued to get new embeddings with clip 1."],
            true, false
        },
        {
            "none in the package",
            new() { SearchModel = "clip 1", QueuedToEmbed = 2 },
            ["The package has no embeddings. 2 items are queued to get them."],
            true, false
        },
        {
            "none in the package, one item",
            new() { SearchModel = "clip 1", QueuedToEmbed = 1 },
            ["The package has no embeddings. 1 item is queued to get them."],
            true, false
        },
        {
            "the package has embeddings and nothing is unavailable",
            new() { SearchModel = "clip 1", QueuedToEmbed = 2, PackageEmbeddingCount = 10 },
            [],
            false, false
        },
    };

    [Theory]
    [MemberData(nameof(EmbeddingCases), DisableDiscoveryEnumeration = true)]
    public Task Footer_Embeddings_SayWhatHappensAndOfferTheRightButton(
        string label, PackageImportSummary summary, string[] lines, bool queue, bool models) => TestApp.RunAsync(async () =>
    {
        await bed.ReplaceAsync([ImportReportTestBed.Item(1, Outcome.Unmatched)], summary: summary);
        bed.Page.OpenQueue = () => { };
        bed.Page.OpenModels = () => { };

        var page = await bed.OpenAsync();

        Assert.True(lines.SequenceEqual(page.Footer), $"{label}: {string.Join(" | ", page.Footer)}");
        Assert.Equal((queue, models), (page.ShowsOpenQueue, page.ShowsOpenModels));
    });

    [Theory]
    [InlineData(null)]
    [InlineData("clip 1")]
    public Task Footer_WithoutAWayToOpenThem_OffersNoButton(string? searchModel) => TestApp.RunAsync(async () =>
    {
        await bed.ReplaceAsync(
            [ImportReportTestBed.Item(1, Outcome.Unmatched)],
            summary: new PackageImportSummary { SearchModel = searchModel, QueuedToEmbed = 2 });

        var page = await bed.OpenAsync();

        Assert.Single(page.Footer);
        Assert.False(page.ShowsOpenQueue || page.ShowsOpenModels);
    });

    private sealed class RefusedByDatabase() : DbException("database or disk is full");
}
