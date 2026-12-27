using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.ViewModels.Import;
using MediaFileClassifier.UseCases.LibraryPackages.ImportReport;
using MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;
using Outcome = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.PackageMatchOutcome;

namespace MediaFileClassifier.Ui.Tests.Import;

/// <summary>The Conflicts tab: yours and incoming, the filters, the bulk picks (with their dates) and Apply.</summary>
public sealed class ConflictsTabViewModelTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Mine = ImportReportTestBed.T0.AddDays(-5);

    private ImportReportTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await ImportReportTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public Task Cards_ShowYoursAndIncomingForEachKind() => TestApp.RunAsync(async () =>
    {
        var page = await OpenAllKindsAsync(Mine.AddDays(1));

        var card = (ConflictCardViewModel)Assert.Single(page.Conflicts.Rows);
        Assert.Equal("i000.jpg — photos", card.Title);
        Assert.Equal("4 conflicts — your value is kept until you choose", page.Conflicts.Header);
        Assert.Equal(
            [
                ("Description", "Mine", "Theirs"),
                ("Favorite", "Favorite", "Not favorite"),
                ("Review", "Reviewed", "Reviewed with edits"),
                ("Tag \"beach\"", "Has the tag", "Tag removed"),
            ],
            card.Fields.Select(field => (field.Label, field.Yours, field.Incoming)).OrderBy(field => field.Label, StringComparer.Ordinal));
        Assert.All(card.Fields, field => Assert.True(field.KeepYours));
        Assert.Equal("i000.jpg, 4 conflicts", card.AccessibleName);
        Assert.All(card.Fields, field => Assert.Equal(("Keep yours: " + field.Yours, "Take incoming: " + field.Incoming), (field.YoursName, field.IncomingName)));
    });

    // The library's date is the field's edit, the favorite's or the review's change; a tag has none and keeps yours.
    [Theory]
    [InlineData(1, new[] { "Description", "Favorite", "Review" })]
    [InlineData(-1, new string[0])]
    [InlineData(0, new string[0])]
    public Task TakeNewer_PicksIncomingOnlyWhenItChangedLaterThanYours(int days, string[] taken) => TestApp.RunAsync(async () =>
    {
        var page = await OpenAllKindsAsync(Mine.AddDays(days));

        await page.Conflicts.TakeNewerCommand.ExecuteAsync(null);

        await TestWait.UntilAsync(() => page.Conflicts.Rows.Count == 1, () => "the card");
        Assert.Equal(taken, Fields(page).Where(field => field.TakeIncoming).Select(field => field.Label).Order(StringComparer.Ordinal));
    });

    [Fact]
    public Task TakeNewer_WithoutAnIncomingDate_KeepsYours() => TestApp.RunAsync(async () =>
    {
        var page = await OpenAllKindsAsync(null);

        await page.Conflicts.TakeNewerCommand.ExecuteAsync(null);

        Assert.False(page.Conflicts.ApplyCommand.CanExecute(null));
        Assert.All(Fields(page), field => Assert.Equal(string.Empty, field.IncomingChanged));
    });

    [Fact]
    public Task Picks_ApplyAndItsMessageCountFields_AndApplySendsTheConflictsToTakeIncoming() => TestApp.RunAsync(async () =>
    {
        var page = await OpenAllKindsAsync(Mine);
        var tab = page.Conflicts;

        await tab.TakeIncomingCommand.ExecuteAsync(null);
        Assert.Equal("Apply 4 changes", tab.ApplyText);
        await tab.KeepMineCommand.ExecuteAsync(null);
        Assert.False(tab.ApplyCommand.CanExecute(null));
        await TestWait.UntilAsync(() => tab.Rows.Count == 1, () => "the card");
        var fields = Fields(page).Take(2).ToList();
        fields[0].TakeIncoming = true;
        fields[1].TakeIncoming = true;
        Assert.Equal("Apply 2 changes", tab.ApplyText);

        await tab.ApplyCommand.ExecuteAsync(null);

        var command = Assert.IsType<ResolvePackageConflictsCommand>(Assert.Single(bed.Sender.Commands));
        Assert.Equal(PackageConflictDecision.TakeIncoming, command.Decision);
        Assert.Equal(fields.Select(field => field.ConflictId).Order(), command.ConflictIds.Order());
        Assert.Equal("Applied 2 changes.", page.Message);
        Assert.False(tab.ApplyCommand.CanExecute(null));
    });

    [Fact]
    public Task Apply_OfOneField_SaysChangeInTheSingular() => TestApp.RunAsync(async () =>
    {
        var page = await OpenAllKindsAsync(Mine);
        Fields(page)[0].TakeIncoming = true;
        var button = page.Conflicts.ApplyText;

        await page.Conflicts.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(("Apply 1 change", "Applied 1 change."), (button, page.Message));
    });

    [Fact]
    public Task Apply_WhenItDoesNotGoThrough_KeepsThePick() => TestApp.RunAsync(async () =>
    {
        bed.Sender.Resolve = _ => new PackageResolveResult(PackageResolveOutcome.DecisionNotStored);
        var page = await OpenAllKindsAsync(Mine);
        Fields(page).First().TakeIncoming = true;

        await page.Conflicts.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(("Your library changed, but the report couldn't record it.", true), (page.Message, page.IsProblem));
        Assert.True(page.Conflicts.ApplyCommand.CanExecute(null));
    });

    [Theory]
    [InlineData("description", "Description")]
    [InlineData("favorite", "Favorite")]
    [InlineData("review", "Review")]
    [InlineData("tags", "Tag \"beach\"")]
    public Task FieldFilter_ShowsOneKind_AndBulkPicksOnlyWhatItShows(string filter, string label) => TestApp.RunAsync(async () =>
    {
        var page = await OpenAllKindsAsync(Mine);
        var tab = page.Conflicts;

        tab.Filter = tab.Filters.Single(choice => choice.Id == filter);
        await TestWait.UntilAsync(() => tab.Rows is [ConflictCardViewModel { Fields.Count: 1 }], () => "one field");
        await tab.TakeIncomingCommand.ExecuteAsync(null);
        tab.Filter = tab.Filters[0];
        await TestWait.UntilAsync(() => tab.Rows is [ConflictCardViewModel { Fields.Count: 4 }], () => "all fields");

        Assert.Equal([label], Fields(page).Where(field => field.TakeIncoming).Select(field => field.Label));
    });

    [Fact]
    public Task Search_ThatMatchesNoName_SaysSo() => TestApp.RunAsync(async () =>
    {
        var page = await OpenAllKindsAsync(Mine);

        page.Conflicts.Search = "I000";
        await TestWait.UntilAsync(() => page.Conflicts.Rows.Count == 1, () => "the card");
        page.Conflicts.Search = "nothing";

        await TestWait.UntilAsync(() => page.Conflicts.NoMatches.Length > 0, () => "the empty text");
        Assert.Equal("No items match this filter.", page.Conflicts.NoMatches);
    });

    [Fact]
    public Task Load_ThatALaterOneOvertook_LeavesTheTabAsTheLaterOneDid() => TestApp.RunAsync(async () =>
    {
        var page = await OpenAllKindsAsync(Mine);
        var tab = page.Conflicts;
        bed.Sender.Query = new ImportReportTestBed.Hold(request => request is GetImportConflictsQuery);
        var hold = bed.Sender.Query;
        var older = tab.LoadAsync();
        await hold.Reached;

        var open = await bed.Library.ImportReport.GetConflictsAsync(Token);
        await bed.Library.ImportReport.DecideConflictsAsync([.. open.Select(conflict => conflict.Id)], PackageConflictDecision.KeepLibrary, Mine, Token);
        // The store's change makes the page read again.
        await TestWait.UntilAsync(() => tab.IsNone, () => "no conflicts");
        hold.Release();
        await older;

        Assert.Equal((true, "0 conflicts — your value is kept until you choose"), (tab.IsNone, tab.Header));
        Assert.Empty(tab.Rows);
    });

    [Fact]
    public Task Cards_ComeFiftyAPage_AndOneConflictIsWrittenInTheSingular() => TestApp.RunAsync(async () =>
    {
        var targets = await bed.AddItemsAsync(51, (_, item) => item.SetFavorite(true, Mine));
        var items = Enumerable.Range(0, 51).Select(index => ImportReportTestBed.Item(index + 1, Outcome.Matched, PackageMatchKind.SameId)).ToList();
        await bed.ReplaceAsync(
            items,
            [.. items.Select((item, index) => ImportReportTestBed.Match(item, targets[index]))],
            [.. items.Select((item, index) => Conflict(item, targets[index], PackageConflictKind.Favorite) with { IncomingFlag = false })]);
        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Conflicts, 50);

        await page.Conflicts.TakeIncomingCommand.ExecuteAsync(null);
        Assert.Equal("Apply 51 changes", page.Conflicts.ApplyText);
        await page.Conflicts.Pager.NextCommand.ExecuteAsync(null);
        await ImportReportTestBed.WaitForRowsAsync(page.Conflicts, 1);

        Assert.True(Fields(page).Single().TakeIncoming);
    });

    [Fact]
    public Task Card_OfAFileThatIsGone_HasNoFileToShow_AndShowInLibraryUsesTheFile() => TestApp.RunAsync(async () =>
    {
        var targets = await bed.AddItemsAsync(1);
        var here = ImportReportTestBed.Item(1, Outcome.Matched, PackageMatchKind.SameId);
        var gone = ImportReportTestBed.Item(2, Outcome.Matched, PackageMatchKind.SameId);
        await bed.ReplaceAsync(
            [here, gone],
            [ImportReportTestBed.Match(here, targets[0])],
            [
                Conflict(here, targets[0], PackageConflictKind.Favorite),
                new PackageImportConflict { PackageItemId = gone.PackageItemId, ItemId = new(Guid.CreateVersion7()), Kind = PackageConflictKind.Favorite },
            ]);
        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Conflicts, 2);
        var cards = page.Conflicts.Rows.Cast<ConflictCardViewModel>().ToList();

        foreach (var card in cards)
        {
            await page.Conflicts.ShowInLibraryCommand.ExecuteAsync(card);
        }

        Assert.Equal([targets[0].Id], bed.LibraryView.Shown);
        Assert.Contains(cards, card => card.Title == "Not in this library any more");
    });

    [Fact]
    public Task TakeIncoming_LeavesOutAFileThatIsGone() => TestApp.RunAsync(async () =>
    {
        var targets = await bed.AddItemsAsync(2);
        var here = ImportReportTestBed.Item(1, Outcome.Matched, PackageMatchKind.SameId);
        var removed = ImportReportTestBed.Item(2, Outcome.Matched, PackageMatchKind.SameId);
        await bed.ReplaceAsync(
            [here, removed],
            [ImportReportTestBed.Match(here, targets[0]), ImportReportTestBed.Match(removed, targets[1])],
            [Conflict(here, targets[0], PackageConflictKind.Favorite), Conflict(removed, targets[1], PackageConflictKind.Favorite)]);
        targets[1].ChangeStatus(MediaItemStatus.Excluded, ImportReportTestBed.T0, "Removed by the user");
        await bed.Library.Items.UpdateAsync(targets[1], Token);
        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Conflicts, 2);

        await page.Conflicts.TakeIncomingCommand.ExecuteAsync(null);
        await page.Conflicts.ApplyCommand.ExecuteAsync(null);

        var open = await bed.Library.ImportReport.GetConflictsAsync(Token);
        var command = Assert.IsType<ResolvePackageConflictsCommand>(Assert.Single(bed.Sender.Commands));
        Assert.Equal([open.Single(conflict => conflict.ItemId == targets[0].Id).Id], command.ConflictIds);
        Assert.Equal([false, true], Fields(page).Select(field => field.CanTakeIncoming).Order());
    });

    private static IReadOnlyList<ConflictFieldViewModel> Fields(ImportReportViewModel page) =>
        [.. page.Conflicts.Rows.Cast<ConflictCardViewModel>().SelectMany(card => card.Fields)];

    private static PackageImportConflict Conflict(PackageImportItem item, MediaItem target, PackageConflictKind kind) => new()
    {
        PackageItemId = item.PackageItemId,
        ItemId = target.Id,
        Kind = kind,
        IncomingFlag = true,
    };

    // One item with a conflict of each kind; yours all changed at Mine.
    [Fact]
    public Task CustomFields_ShowTheirNamesAndValues_AndADeletedOneCannotBeTaken() => TestApp.RunAsync(async () =>
    {
        var target = (await bed.AddItemsAsync(1))[0];
        var stars = await AddFieldAsync("Stars", CustomFieldType.Rating);
        await bed.Library.Metadata.UpdateAsync(target.Id, metadata => metadata.SetCustomValue(stars, CustomFieldValue.FromRating(2), Mine), Token);
        var item = ImportReportTestBed.Item(1, Outcome.Matched, PackageMatchKind.SameId);
        await bed.ReplaceAsync(
            [item],
            [ImportReportTestBed.Match(item, target)],
            [
                Conflict(item, target, PackageConflictKind.CustomField) with { CustomFieldId = stars, Incoming = CustomFieldValue.FromRating(5).ToLogValue(), IncomingChangedAt = Mine.AddDays(1) },
                Conflict(item, target, PackageConflictKind.CustomField) with { CustomFieldId = Id<CustomField>.New(), Incoming = CustomFieldValue.FromText("Rome").ToLogValue() },
            ]);
        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Conflicts, 1);

        Assert.Equal(
            [(string.Empty, string.Empty, "Rome", false), ("Stars", "2", "5", true)],
            Fields(page).Select(field => (field.Label, field.Yours, field.Incoming, field.CanTakeIncoming)).OrderBy(field => field.Label, StringComparer.Ordinal));
        await page.Conflicts.TakeNewerCommand.ExecuteAsync(null);
        Assert.Equal("Apply 1 change", page.Conflicts.ApplyText);
        await page.Conflicts.TakeIncomingCommand.ExecuteAsync(null);
        Assert.Equal("Apply 1 change", page.Conflicts.ApplyText);
    });

    private async Task<Id<CustomField>> AddFieldAsync(string name, CustomFieldType type)
    {
        var field = new CustomField { Id = Id<CustomField>.New(), Name = name, Type = type, CreatedAt = Mine };
        await bed.Library.CustomFields.AddAsync(field, [], Token);
        return field.Id;
    }

    private async Task<ImportReportViewModel> OpenAllKindsAsync(DateTimeOffset? theirs)
    {
        var target = (await bed.AddItemsAsync(1, (_, item) => item.SetFavorite(true, Mine)))[0];
        await bed.Library.Items.SetReviewAsync([target.Id], ReviewOutcome.Accepted, Mine, Token);
        await bed.Library.Metadata.UpdateAsync(
            target.Id,
            metadata =>
            {
                metadata.EditValue(DescriptiveField.Description, FieldValue.FromText("Mine"), Mine);
                metadata.AddTag(TagName.From("beach"), Mine);
            },
            Token);
        var item = ImportReportTestBed.Item(1, Outcome.Matched, PackageMatchKind.SameId);
        await bed.ReplaceAsync(
            [item],
            [ImportReportTestBed.Match(item, target)],
            [
                Conflict(item, target, PackageConflictKind.UserValue) with { Field = DescriptiveField.Description, Incoming = FieldValue.FromText("Theirs"), IncomingChangedAt = theirs },
                Conflict(item, target, PackageConflictKind.Tag) with { Tag = TagName.From("beach"), IncomingFlag = false, IncomingChangedAt = theirs },
                Conflict(item, target, PackageConflictKind.Favorite) with { IncomingFlag = false, IncomingChangedAt = theirs },
                Conflict(item, target, PackageConflictKind.ReviewStatus) with { IncomingOutcome = ReviewOutcome.Edited, IncomingChangedAt = theirs },
            ]);
        var page = await bed.OpenAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Conflicts, 1);
        return page;
    }
}
