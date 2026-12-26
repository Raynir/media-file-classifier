using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.ViewModels.Import;
using MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;
using Outcome = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.PackageMatchOutcome;

namespace MediaFileClassifier.Ui.Tests.Import;

/// <summary>The Needs review tab: rows, pages, bulk picks and what Apply sends.</summary>
public sealed class ReviewTabViewModelTests : IAsyncLifetime
{
    private ImportReportTestBed bed = null!;

    public async ValueTask InitializeAsync() => bed = await ImportReportTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public Task Rows_DescribeTheMatch_AndCountTheOtherFilesInTheSingular() => TestApp.RunAsync(async () =>
    {
        var targets = await bed.AddItemsAsync(2);
        var look = ImportReportTestBed.Item(1, Outcome.NeedsReview, PackageMatchKind.LookAlike, 98);
        var name = ImportReportTestBed.Item(2, Outcome.NeedsReview, PackageMatchKind.NameAndMetadata);
        await bed.ReplaceAsync(
            [look, name],
            [ImportReportTestBed.Match(look, targets[0]), ImportReportTestBed.Match(look, targets[1], rank: 1), ImportReportTestBed.Match(name, targets[1])]);
        bed.Sender.Details[look.PackageItemId] = new PackageItemDetails(3, "A dog");

        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 2);

        var first = (ReviewRowViewModel)page.Review.Rows[0];
        Assert.Equal("IMG_0001.jpg", first.PackageName);
        Assert.Equal("i000.jpg", first.LibraryName);
        Assert.Equal("Look-alike 98% · Also matches 1 other file", first.MatchText);
        Assert.Equal("A dog", first.Description);
        Assert.EndsWith("Tags: 3", first.PackageFacts, StringComparison.Ordinal);
        Assert.StartsWith("photos · ", first.LibraryFacts, StringComparison.Ordinal);
        Assert.Equal("Name and size", ((ReviewRowViewModel)page.Review.Rows[1]).MatchText);
        Assert.Equal("2 matches need your review", page.Review.Header);
        Assert.Equal("IMG_0001.jpg, matches i000.jpg, look-alike 98 percent, not decided", first.AccessibleName);
        Assert.Equal(("Merge IMG_0001.jpg into i000.jpg", "Skip IMG_0001.jpg"), (first.MergeName, first.SkipName));
        Assert.Equal("Merge all 2 shown matches", page.Review.MergeAllName);
        Assert.Equal("Needs review, 2", page.ReviewName);

        first.IsMerge = true;
        Assert.EndsWith("percent, merge", first.AccessibleName, StringComparison.Ordinal);
        first.IsSkip = true;
        Assert.EndsWith("percent, skip", first.AccessibleName, StringComparison.Ordinal);
    });

    [Fact]
    public Task Row_WhoseLibraryFileIsGone_SaysSo_AndCannotBeMerged() => TestApp.RunAsync(async () =>
    {
        var gone = ImportReportTestBed.Item(1, Outcome.NeedsReview, PackageMatchKind.NameAndMetadata);
        await bed.ReplaceAsync([gone], [new PackageImportMatch { PackageItemId = gone.PackageItemId, ItemId = new(Guid.CreateVersion7()), Rank = 0 }]);

        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 1);
        var row = (ReviewRowViewModel)page.Review.Rows[0];
        row.IsMerge = true;

        Assert.Equal(("Not in this library any more", "1 match needs your review"), (row.LibraryName, page.Review.Header));
        Assert.Null(row.ItemId);
        Assert.False(page.Review.ApplyCommand.CanExecute(null));
        await page.Review.OpenCommand.ExecuteAsync(row);
        Assert.Empty(bed.LibraryView.Opened);
    });

    [Fact]
    public Task Picks_AreExclusive_CanBeTakenBack_AndAreKeptAcrossPages() => TestApp.RunAsync(async () =>
    {
        await bed.ReviewReportAsync(51);
        var page = await bed.OpenAsync();
        var review = page.Review;
        await ImportReportTestBed.WaitForRowsAsync(review, 50);
        var row = (ReviewRowViewModel)review.Rows[0];
        var other = (ReviewRowViewModel)review.Rows[1];

        row.IsMerge = true;
        row.IsSkip = true;
        other.IsMerge = true;
        other.IsMerge = false;

        Assert.False(row.IsMerge);
        Assert.Equal(PackageItemDecision.Skip, row.Decision);
        Assert.Equal("Apply 1 decision", review.ApplyText);

        await review.Pager.NextCommand.ExecuteAsync(null);
        await ImportReportTestBed.WaitForRowsAsync(review, 1);
        ((ReviewRowViewModel)review.Rows[0]).IsMerge = true;
        await review.Pager.PreviousCommand.ExecuteAsync(null);
        await ImportReportTestBed.WaitForRowsAsync(review, 50);

        Assert.True(((ReviewRowViewModel)review.Rows[0]).IsSkip);
        Assert.Equal("Apply 2 decisions", review.ApplyText);
    });

    [Fact]
    public Task Filter_ShowsOneKind_AndSaysWhenItShowsNothing() => TestApp.RunAsync(async () =>
    {
        await bed.ReviewReportAsync(1);
        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 1);

        page.Review.Filter = page.Review.Filters.Single(filter => filter.Kind == PackageMatchKind.NameAndMetadata);

        await TestWait.UntilAsync(() => page.Review.NoMatches.Length > 0, () => "the empty text");
        Assert.Equal("No items match this filter.", page.Review.NoMatches);
        Assert.True(page.Review.IsEmpty);
        Assert.False(page.Review.IsNone);

        // Nothing to pick, so nothing is picked.
        await page.Review.MergeAllCommand.ExecuteAsync(null);
        Assert.False(page.Review.ApplyCommand.CanExecute(null));
    });

    [Fact]
    public Task Load_ThatALaterOneOvertook_LeavesTheTabAsTheLaterOneDid() => TestApp.RunAsync(async () =>
    {
        await bed.ReviewReportAsync(51);
        var page = await bed.OpenAsync();
        var review = page.Review;
        review.Filter = review.Filters.Single(filter => filter.Kind == PackageMatchKind.LookAlike);
        await review.LoadAsync();
        var hold = bed.HoldCount(filter => filter.Kind == PackageMatchKind.LookAlike);
        var older = review.LoadAsync();
        await hold.Reached;

        review.Filter = review.Filters.Single(filter => filter.Kind == PackageMatchKind.NameAndMetadata);
        await TestWait.UntilAsync(() => review.NoMatches.Length > 0, () => "the empty text");
        hold.Release();
        await older;
        await review.SkipAllCommand.ExecuteAsync(null);

        Assert.Equal((1, "Apply 0 decisions"), (review.Pager.PageCount, review.ApplyText));
        Assert.Empty(review.Rows);
    });

    [Theory]
    [InlineData("98", 2)]
    [InlineData("95", 5)]
    [InlineData("90", 10)]
    public Task MergeSimilar_PicksTheLookAlikesFromThatSimilarity(string minimum, int picked) => TestApp.RunAsync(async () =>
    {
        // Similarities 99, 98, 97 … 80.
        await bed.ReviewReportAsync(20);
        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 20);

        await page.Review.MergeSimilarCommand.ExecuteAsync(minimum);

        Assert.Equal($"Apply {picked} decisions", page.Review.ApplyText);
        Assert.Equal(picked, page.Review.Rows.Cast<ReviewRowViewModel>().Count(row => row.IsMerge));
        Assert.Empty(bed.Dialogs.Questions);
    });

    [Theory]
    [InlineData(true, "Apply 51 decisions")]
    [InlineData(false, "Apply 0 decisions")]
    public Task MergeAll_OfMoreThanAPage_AsksFirst(bool answer, string applyText) => TestApp.RunAsync(async () =>
    {
        await bed.ReviewReportAsync(51);
        bed.Dialogs.Answer = answer;
        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 50);

        await page.Review.MergeAllCommand.ExecuteAsync(null);

        Assert.Equal(["Merge 51 matches?"], bed.Dialogs.Questions);
        Assert.Equal(applyText, page.Review.ApplyText);
    });

    [Theory]
    [InlineData(PackageMatchKind.LookAlike, "Merge 51 look-alike matches?")]
    [InlineData(PackageMatchKind.NameAndMetadata, "Merge 51 matches?")]
    public Task MergeAll_UnderAFilter_NamesLookAlikesOnlyUnderTheirs(PackageMatchKind kind, string question) => TestApp.RunAsync(async () =>
    {
        var targets = await bed.AddItemsAsync(51);
        var package = Enumerable.Range(1, 51).Select(number => ImportReportTestBed.Item(number, Outcome.NeedsReview, kind, 90)).ToList();
        await bed.ReplaceAsync(package, [.. package.Select((item, index) => ImportReportTestBed.Match(item, targets[index]))]);
        var page = await bed.OpenAsync();
        page.Review.Filter = page.Review.Filters.Single(filter => filter.Kind == kind);
        await page.Review.LoadAsync();

        await page.Review.MergeAllCommand.ExecuteAsync(null);

        Assert.Equal([question], bed.Dialogs.Questions);
    });

    [Fact]
    public Task SkipAll_OfMoreThanAPage_DoesNotAsk() => TestApp.RunAsync(async () =>
    {
        await bed.ReviewReportAsync(51);
        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 50);

        await page.Review.SkipAllCommand.ExecuteAsync(null);

        Assert.Empty(bed.Dialogs.Questions);
        Assert.Equal("Apply 51 decisions", page.Review.ApplyText);
    });

    [Fact]
    public Task Apply_SendsSkipsOnce_AndOneMergeOfAllPicksWithAllTheirFiles() => TestApp.RunAsync(async () =>
    {
        var targets = await bed.AddItemsAsync(3);
        var two = ImportReportTestBed.Item(1, Outcome.NeedsReview, PackageMatchKind.LookAlike, 99);
        var one = ImportReportTestBed.Item(2, Outcome.NeedsReview, PackageMatchKind.LookAlike, 98);
        var skipped = ImportReportTestBed.Item(3, Outcome.NeedsReview, PackageMatchKind.LookAlike, 97);
        await bed.ReplaceAsync(
            [two, one, skipped],
            [
                ImportReportTestBed.Match(two, targets[1], rank: 1),
                ImportReportTestBed.Match(two, targets[0]),
                ImportReportTestBed.Match(one, targets[2]),
                ImportReportTestBed.Match(skipped, targets[2]),
            ]);
        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 3);
        var rows = page.Review.Rows.Cast<ReviewRowViewModel>().ToDictionary(row => row.PackageItemId);
        rows[two.PackageItemId].IsMerge = true;
        rows[one.PackageItemId].IsMerge = true;
        rows[skipped.PackageItemId].IsSkip = true;

        await page.Review.ApplyCommand.ExecuteAsync(null);

        var skip = Assert.IsType<DecidePackageMatchesCommand>(bed.Sender.Commands[0]);
        Assert.Equal((PackageItemDecision.Skip, skipped.PackageItemId), (skip.Decision, Assert.Single(skip.PackageItemIds)));
        Assert.Equal(2, bed.Sender.Commands.Count);
        var merges = Assert.IsType<MergePackageMatchesCommand>(bed.Sender.Commands[1]).Pairs.ToLookup(pair => pair.PackageItemId, pair => pair.TargetItemId);
        Assert.Equal(2, merges.Count);
        Assert.Equal([targets[0].Id, targets[1].Id], merges[two.PackageItemId]);
        Assert.Equal([targets[2].Id], merges[one.PackageItemId]);
        Assert.Equal(("Applied 3 decisions.", false), (page.Message, page.IsProblem));
        Assert.False(page.Review.ApplyCommand.CanExecute(null));
    });

    [Fact]
    public Task Apply_OfOneDecision_SaysSoInTheSingular() => TestApp.RunAsync(async () =>
    {
        await bed.ReviewReportAsync(1);
        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 1);
        ((ReviewRowViewModel)page.Review.Rows[0]).IsMerge = true;

        await page.Review.ApplyCommand.ExecuteAsync(null);

        Assert.Equal("Applied 1 decision.", page.Message);
    });

    [Theory]
    [InlineData(PackageItemDecision.Skip, 1)]
    [InlineData(PackageItemDecision.Merge, 1)]
    public Task Apply_WhenItDoesNotGoThrough_StopsAndKeepsThePicks(PackageItemDecision first, int commands) => TestApp.RunAsync(async () =>
    {
        await bed.ReviewReportAsync(2);
        bed.Sender.Resolve = _ => new PackageResolveResult(PackageResolveOutcome.ImportRunning);
        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 2);
        foreach (var row in page.Review.Rows.Cast<ReviewRowViewModel>())
        {
            row.IsMerge = first == PackageItemDecision.Merge;
            row.IsSkip = first == PackageItemDecision.Skip;
        }

        await page.Review.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(commands, bed.Sender.Commands.Count);
        Assert.Equal(("Apply 2 decisions", "An import is running. Try again when it is done."), (page.Review.ApplyText, page.Message));
    });

    [Fact]
    public Task Apply_WhenTheSenderFails_SaysTheLibraryIsNotAvailable() => TestApp.RunAsync(async () =>
    {
        await bed.ReviewReportAsync(1);
        bed.Sender.Resolve = _ => throw new IOException("gone");
        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 1);
        ((ReviewRowViewModel)page.Review.Rows[0]).IsMerge = true;

        await page.Review.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(("The library isn't available.", true, "Apply 1 decision"), (page.Message, page.IsProblem, page.Review.ApplyText));
    });

    [Fact]
    public Task MergeAll_WithARemovedLibraryFile_LeavesItOutOfTheMerge() => TestApp.RunAsync(async () =>
    {
        var (package, targets) = await bed.ReviewReportAsync(2);
        targets[0].ChangeStatus(MediaItemStatus.Excluded, ImportReportTestBed.T0, "Removed by the user");
        await bed.Library.Items.UpdateAsync(targets[0], TestContext.Current.CancellationToken);
        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 2);

        await page.Review.MergeAllCommand.ExecuteAsync(null);
        await page.Review.ApplyCommand.ExecuteAsync(null);

        var gone = (ReviewRowViewModel)page.Review.Rows[0];
        Assert.Equal(("Not in this library any more", 0), (gone.LibraryName, gone.Candidates.Count));
        var merge = Assert.IsType<MergePackageMatchesCommand>(Assert.Single(bed.Sender.Commands));
        Assert.Equal([new PackageMergePair(package[1].PackageItemId, targets[1].Id)], merge.Pairs);
    });

    [Fact]
    public Task MergeAll_LeavesARowWithoutAMatchUnpicked_AndSkipAllPicksIt() => TestApp.RunAsync(async () =>
    {
        await bed.ReplaceAsync([ImportReportTestBed.Item(1, Outcome.NeedsReview, PackageMatchKind.NameAndMetadata)]);
        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 1);

        await page.Review.MergeAllCommand.ExecuteAsync(null);
        var merge = page.Review.ApplyText;
        await page.Review.SkipAllCommand.ExecuteAsync(null);

        Assert.Equal(("Apply 0 decisions", "Apply 1 decision"), (merge, page.Review.ApplyText));
    });

    [Theory]
    [InlineData(PackageResolveOutcome.ItemGone, "Some files are no longer in the library. The list was refreshed.", "Apply 0 decisions")]
    [InlineData(PackageResolveOutcome.UnknownChoice, "The list changed. It was refreshed.", "Apply 3 decisions")]
    public Task Apply_WhenTheMergeSaysAProblem_KeepsOnlyThePicksNotMerged(PackageResolveOutcome outcome, string message, string applyText) => TestApp.RunAsync(async () =>
    {
        await bed.ReviewReportAsync(3);
        bed.Sender.Resolve = _ => new PackageResolveResult(outcome);
        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 3);
        await page.Review.MergeAllCommand.ExecuteAsync(null);

        await page.Review.ApplyCommand.ExecuteAsync(null);

        Assert.Single(bed.Sender.Commands);
        Assert.Equal((message, true, applyText), (page.Message, page.IsProblem, page.Review.ApplyText));
    });

    [Fact]
    public Task Apply_WhileMerging_ShowsProgress_AndCancelKeepsThePicksNotMerged() => TestApp.RunAsync(async () =>
    {
        var (package, _) = await bed.ReviewReportAsync(3);
        IProgress<PackageResolveProgress>? progress = null;
        bed.Sender.Merge = async (command, token) =>
        {
            progress = command.Progress;
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var registration = token.Register(() => cancelled.TrySetResult());
            await cancelled.Task;
            return new PackageResolveResult(PackageResolveOutcome.Stopped, 1) { MergedPackageItemIds = [package[0].PackageItemId] };
        };
        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 3);
        await page.Review.MergeAllCommand.ExecuteAsync(null);
        Assert.False(page.CancelMergeCommand.CanExecute(null));

        var applying = page.Review.ApplyCommand.ExecuteAsync(null);

        Assert.Equal((true, true, false), (page.IsBusy, page.IsMerging, page.ShowsBusy));
        Assert.Equal("Merging 0 of 3 matches…", page.MergeText);
        progress!.Report(new(1, 3));
        await TestWait.UntilAsync(() => page.MergeDone == 1, () => "the progress");
        Assert.Equal(("Merging 1 of 3 matches…", 3), (page.MergeText, page.MergeTotal));

        page.CancelMergeCommand.Execute(null);
        Assert.False(page.CancelMergeCommand.CanExecute(null));
        await applying;

        Assert.Equal((false, false), (page.IsBusy, page.IsMerging));
        Assert.Equal(("Stopped. Merged 1 of 3 matches; the others still need review.", false), (page.Message, page.IsProblem));
        Assert.Equal("Apply 2 decisions", page.Review.ApplyText);
    });

    [Fact]
    public Task Apply_WhenALaterPartFails_SaysWhatWasKept() => TestApp.RunAsync(async () =>
    {
        var (package, _) = await bed.ReviewReportAsync(3);
        bed.Sender.Resolve = _ => new PackageResolveResult(PackageResolveOutcome.Interrupted, 2)
        {
            MergedPackageItemIds = [package[0].PackageItemId, package[1].PackageItemId],
        };
        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 3);
        await page.Review.MergeAllCommand.ExecuteAsync(null);

        await page.Review.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(("Merging failed after 2 of 3 matches. Those are kept; apply again for the others.", true), (page.Message, page.IsProblem));
        Assert.Equal("Apply 1 decision", page.Review.ApplyText);
    });

    [Fact]
    public Task Open_AsksTheLibraryViewForTheFirstMatch() => TestApp.RunAsync(async () =>
    {
        var (_, targets) = await bed.ReviewReportAsync(1);
        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 1);

        await page.Review.OpenCommand.ExecuteAsync((ReviewRowViewModel)page.Review.Rows[0]);

        Assert.Equal([targets[0].Id], bed.LibraryView.Opened);
    });
}
