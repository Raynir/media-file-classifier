using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Text;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.ViewModels.Review;
using MediaFileClassifier.UseCases.Browsing.ItemDetails;
using MediaFileClassifier.UseCases.Review.CompareRuns;

namespace MediaFileClassifier.Ui.Tests.Review;

/// <summary>
/// Tests for <see cref="RunComparisonViewModel"/> (E08-S06-T01): every field type is compared correctly — text fields
/// with word differences, list fields and tags with +/− entries — the Your value column with its pill, a previous run
/// that wasn't kept, the unchanged rows and the no-differences state.
/// </summary>
public sealed class RunComparisonViewModelTests
{
    [Fact]
    public async Task TextField_StrikesRemovedWordsInPrevious_AndUnderlinesInsertedWordsInNew()
    {
        var runs = new Runs();
        runs.Apply([(DescriptiveField.Description, FieldValue.FromText("A red car parked outside"))]);
        runs.Apply([(DescriptiveField.Description, FieldValue.FromText("A blue car parked outside"))]);

        var model = await runs.OpenAsync();

        var row = Assert.Single(model.ChangedRows);
        Assert.Equal("Description", row.Label);
        Assert.Equal(
            [new DiffSegment("A", DiffKind.Same), new DiffSegment("red", DiffKind.Removed), new DiffSegment("car parked outside", DiffKind.Same)],
            row.Previous.Segments);
        Assert.Equal(
            [new DiffSegment("A", DiffKind.Same), new DiffSegment("blue", DiffKind.Inserted), new DiffSegment("car parked outside", DiffKind.Same)],
            row.New.Segments);
        Assert.True(row.Previous.IsText);
        Assert.Equal("Description, changed. Previous: A red car parked outside. New: A blue car parked outside.", row.AccessibleName);
    }

    [Fact]
    public async Task TextField_MissingOnOneSide_ShowsADash_AndMarksTheWholeOtherValue()
    {
        var runs = new Runs();
        runs.Apply([(DescriptiveField.Description, FieldValue.FromText("Same"))]);
        runs.Apply([(DescriptiveField.Description, FieldValue.FromText("Same")), (DescriptiveField.Title, FieldValue.FromText("Beach day"))]);

        var model = await runs.OpenAsync();

        var row = Assert.Single(model.ChangedRows);
        Assert.Equal("Title", row.Label);
        Assert.Equal("—", row.Previous.Placeholder);
        Assert.Equal([new DiffSegment("Beach day", DiffKind.Inserted)], row.New.Segments);
    }

    [Fact]
    public async Task ListField_MarksEntriesTheNewRunAdded_AndOnesItDropped()
    {
        var runs = new Runs();
        runs.Apply([(DescriptiveField.Objects, FieldValue.FromList(["person", "sea"]))]);
        runs.Apply([(DescriptiveField.Objects, FieldValue.FromList(["person", "dog"]))]);

        var model = await runs.OpenAsync();

        var row = Assert.Single(model.ChangedRows);
        Assert.Equal("Objects", row.Label);
        Assert.True(row.Previous.IsChips);
        Assert.Equal([new ComparisonChip("person", DiffKind.Same), new ComparisonChip("−sea", DiffKind.Removed)], row.Previous.Chips);
        Assert.Equal([new ComparisonChip("person", DiffKind.Same), new ComparisonChip("+dog", DiffKind.Inserted)], row.New.Chips);
    }

    [Fact]
    public async Task Tags_ShowUnchangedThenAddedAndRemovedChips_AndAUserOwnedTagIsNeutral()
    {
        var runs = new Runs();
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach"))], ["beach", "sea", "sunset"]);
        runs.Metadata.AddTag(TagName.From("sunset"), runs.Tick());
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach"))], ["beach", "dog"]);

        var model = await runs.OpenAsync();

        var row = Assert.Single(model.ChangedRows);
        Assert.Equal("Tags", row.Label);
        Assert.Equal(["beach", "sea", "sunset"], row.Previous.Chips.Select(chip => chip.Text));
        Assert.Equal(["beach", "+dog", "−sea", "−sunset"], row.New.Chips.Select(chip => chip.Text));
        Assert.Equal([DiffKind.Same, DiffKind.Inserted, DiffKind.Removed, DiffKind.Removed], row.New.Chips.Select(chip => chip.Kind));
        var yours = row.New.Chips.Single(chip => chip.Text == "−sunset");
        Assert.True(yours.IsNeutral);
        Assert.Equal("Already yours", yours.Tip);
        Assert.False(row.New.Chips.Single(chip => chip.Text == "+dog").IsNeutral);
        Assert.Equal(3, row.TagChanges.Count);
    }

    [Fact]
    public async Task UserColumn_IsShownWithTheEditedPill_WhenAFieldHasAUserValue()
    {
        var runs = new Runs();
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach"))]);
        runs.Metadata.EditValue(DescriptiveField.Title, FieldValue.FromText("Sunny day"), runs.Tick());
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach day"))]);

        var model = await runs.OpenAsync();

        Assert.True(model.ShowsUserColumn);
        var row = Assert.Single(model.ChangedRows);
        Assert.True(row.ShowsUserColumn);
        Assert.True(row.IsEdited);
        Assert.False(row.IsAccepted);
        Assert.Equal("Sunny day", row.User.Text);
        Assert.Equal("Title, changed. Previous: Beach. New: Beach day. Your value: Sunny day, edited", row.AccessibleName);
    }

    [Fact]
    public async Task UserColumn_ShowsTheAcceptedPill_ForAnAcceptedValue()
    {
        var runs = new Runs();
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach"))]);
        runs.Metadata.AcceptAiValue(DescriptiveField.Title, runs.Tick());
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach day"))]);

        var model = await runs.OpenAsync();

        var row = Assert.Single(model.ChangedRows);
        Assert.True(row.IsAccepted);
        Assert.False(row.IsEdited);
        Assert.Equal("Beach", row.User.Text);
    }

    [Fact]
    public async Task UserColumn_IsHidden_AndCellsShowADash_WithoutUserValues()
    {
        var runs = new Runs();
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach"))]);
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach day"))]);

        var model = await runs.OpenAsync();

        Assert.False(model.ShowsUserColumn);
        var row = Assert.Single(model.ChangedRows);
        Assert.False(row.ShowsUserColumn);
        Assert.Equal("—", row.User.Placeholder);
        Assert.False(row.IsEdited || row.IsAccepted);
    }

    [Fact]
    public async Task PreviousRunNotKept_ReadsNotKept_AndTheRowNamesItsOwnRunsInTheTooltip()
    {
        var runs = new Runs();
        runs.Apply([(DescriptiveField.OcrText, FieldValue.FromText("EXIT"))], analyzer: AnalyzerKeys.Ocr, retained: 0);
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach"))]);
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach day"))]);

        var model = await runs.OpenAsync();

        Assert.Equal("Previous run: llava · " + Ui.Localization.Format.Date(runs.Previous!.CompletedAt!.Value), model.PreviousRunText);
        Assert.StartsWith("New run: llava · ", model.NewRunText, StringComparison.Ordinal);
        Assert.Null(Assert.Single(model.ChangedRows).RunsTip);
        var ocr = Assert.Single(model.UnchangedRows);
        Assert.Equal("Text in the image (OCR)", ocr.Label);
        Assert.Equal("Not kept", ocr.Previous.Placeholder);
        Assert.Equal([new DiffSegment("EXIT", DiffKind.Same)], ocr.New.Segments);
        Assert.Contains("Previous run: Not kept", ocr.RunsTip, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnchangedFields_CollapseBehindTheirCount_AndExpandUntinted()
    {
        var runs = new Runs();
        (DescriptiveField, FieldValue)[] same = [(DescriptiveField.Summary, FieldValue.FromText("Calm")), (DescriptiveField.Scenes, FieldValue.FromList(["beach"]))];
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach")), .. same]);
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach day")), .. same]);

        var model = await runs.OpenAsync();

        Assert.Single(model.ChangedRows);
        Assert.Equal(["Summary", "Scenes"], model.UnchangedRows.Select(row => row.Label));
        Assert.All(model.UnchangedRows, row => Assert.False(row.IsChanged));
        Assert.Equal([new DiffSegment("Calm", DiffKind.Same)], model.UnchangedRows[0].Previous.Segments);
        Assert.Equal("2 fields unchanged", model.UnchangedText);
        Assert.False(model.IsUnchangedExpanded);

        model.ToggleUnchangedCommand.Execute(null);

        Assert.True(model.IsUnchangedExpanded);
    }

    [Fact]
    public async Task RunsThatAgree_ShowTheNoDifferencesState_AndTheLinkBackCloses()
    {
        var runs = new Runs();
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach"))], ["beach"]);
        runs.Apply([(DescriptiveField.Title, FieldValue.FromText("Beach"))], ["beach"]);
        var closed = 0;

        var model = await runs.OpenAsync(() => closed++);

        Assert.True(model.IsNoDifferences);
        Assert.False(model.HasDifferences);
        Assert.Empty(model.ChangedRows);
        Assert.Equal(["Title", "Tags"], model.UnchangedRows.Select(row => row.Label));

        model.CloseCommand.Execute(null);

        Assert.Equal(1, closed);
    }

    [Fact]
    public async Task ItemWithoutAiRuns_SaysSo()
    {
        var runs = new Runs();

        var model = await runs.OpenAsync();

        Assert.False(model.IsNoDifferences);
        Assert.Equal("This item has no AI results to compare.", model.Message);
    }

    /// <summary>
    /// Applies describer (or other) runs to one item's metadata, and answers the comparison and details queries.
    /// </summary>
    private sealed class Runs : FakeSender
    {
        private readonly ModelRegistration model = ModelRegistration.Create("onnx", "llava", "1.6", null, null, DateTimeOffset.UnixEpoch);
        private DateTimeOffset now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

        public Runs() => Metadata = new ItemMetadata(ItemId);

        public Id<MediaItem> ItemId { get; } = Id<MediaItem>.New();

        public ItemMetadata Metadata { get; }

        public AnalysisRun? Previous { get; private set; }

        public DateTimeOffset Tick() => now = now.AddDays(1);

        public void Apply(IEnumerable<(DescriptiveField Field, FieldValue Value)> values, string[]? tags = null, string analyzer = AnalyzerKeys.Describer, int retained = 1)
        {
            var at = Tick();
            var run = AnalysisRun.Start(ItemId, analyzer, model, "v1", at);
            run.Complete(at);
            if (analyzer == AnalyzerKeys.Describer)
            {
                Previous = Metadata.GetActiveRun(analyzer);
            }

            Metadata.ApplyRun(
                run,
                values.Select(value => AiFieldValue.For(run, value.Field, value.Value, null, at)),
                (tags ?? []).Select(tag => TagAssignment.Ai(run, TagName.From(tag), 0.8, at)),
                retained);
        }

        public async Task<RunComparisonViewModel> OpenAsync(Action? close = null)
        {
            var comparison = new RunComparisonViewModel(this, TestLocalizer.EnUs());
            await comparison.OpenAsync(ItemId, close ?? (() => { }));
            return comparison;
        }

        protected override object? Handle(object request) => request switch
        {
            GetRunComparisonQuery => Metadata.CompareRuns() is { } comparison
                ? new RunComparisonView(ItemId, comparison, new Dictionary<Id<ModelRegistration>, string> { [model.Id] = "llava" })
                : null,
            GetItemDetailsQuery => null,
            _ => base.Handle(request),
        };
    }
}
