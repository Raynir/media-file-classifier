using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Metadata;

namespace MediaFileClassifier.Domain.Tests.Metadata;

/// <summary>
/// Tests for staged runs (E08-S06-T03): <see cref="ItemMetadata.StageRun"/>, approving, discarding and resolving them.
/// </summary>
public sealed class StagedRunTests
{
    private static readonly TagName Sea = TagName.From("sea");
    private static readonly TagName Dog = TagName.From("dog");

    private readonly ComparisonFixture fixture = new();

    private ItemMetadata Metadata => fixture.Metadata;

    [Fact]
    public void StageRun_ChangesNoEffectiveValueTagOrSuggestion()
    {
        var active = fixture.Run([(DescriptiveField.Title, FieldValue.FromText("Beach"))], ["sea"]);
        Metadata.EditValue(DescriptiveField.Summary, FieldValue.FromText("Mine"), fixture.Tick());

        var staged = fixture.Stage([(DescriptiveField.Title, FieldValue.FromText("Beach day")), (DescriptiveField.Summary, FieldValue.FromText("New"))], ["dog"]);

        Assert.Equal("Beach", Metadata.GetEffectiveValue(DescriptiveField.Title)!.Value.Text);
        Assert.Equal(["sea"], Metadata.GetEffectiveTags().Select(tag => tag.Tag.Value));
        Assert.False(Metadata.HasNewAiSuggestions);
        Assert.Same(active, Metadata.GetActiveRun(AnalyzerKeys.Describer));
        Assert.Same(staged, Metadata.GetStagedRun(AnalyzerKeys.Describer));
        Assert.Empty(Metadata.GetPreviousRuns(AnalyzerKeys.Describer));
        Assert.True(staged.IsStaged && !staged.IsActive);
    }

    [Fact]
    public void ApproveStagedRun_AppliesItLikeANormalRun_UserValuesGetSuggestions()
    {
        var first = fixture.Run([(DescriptiveField.Title, FieldValue.FromText("Beach")), (DescriptiveField.Summary, FieldValue.FromText("Old"))]);
        Metadata.EditValue(DescriptiveField.Summary, FieldValue.FromText("Mine"), fixture.Tick());
        var staged = fixture.Stage([(DescriptiveField.Title, FieldValue.FromText("Beach day")), (DescriptiveField.Summary, FieldValue.FromText("New"))]);

        var result = Metadata.ApproveStagedRun(AnalyzerKeys.Describer, 1);

        Assert.True(result.EffectiveValuesChanged);
        Assert.Equal("Beach day", Metadata.GetEffectiveValue(DescriptiveField.Title)!.Value.Text);
        Assert.Equal("Mine", Metadata.GetEffectiveValue(DescriptiveField.Summary)!.Value.Text);
        Assert.Equal(staged.Id, Metadata.GetUserValue(DescriptiveField.Summary)!.SuggestionRunId);
        Assert.True(staged.IsActive && !staged.IsStaged);
        Assert.Equal([first], Metadata.GetPreviousRuns(AnalyzerKeys.Describer));
    }

    [Fact]
    public void DiscardStagedRun_RemovesItAndItsResults()
    {
        fixture.Run([(DescriptiveField.Title, FieldValue.FromText("Beach"))]);
        var staged = fixture.Stage([(DescriptiveField.Title, FieldValue.FromText("Beach day"))], ["dog"]);

        Assert.True(Metadata.DiscardStagedRun(AnalyzerKeys.Describer));

        Assert.Null(Metadata.GetStagedRun(AnalyzerKeys.Describer));
        Assert.DoesNotContain(Metadata.AiValues, value => value.RunId == staged.Id);
        Assert.DoesNotContain(Metadata.Tags, tag => tag.RunId == staged.Id);
        Assert.False(Metadata.DiscardStagedRun(AnalyzerKeys.Describer));
    }

    [Fact]
    public void NewerRun_ReplacesTheStagedRun_StagedOrNot()
    {
        fixture.Run([(DescriptiveField.Title, FieldValue.FromText("A"))]);
        var stagedOnce = fixture.Stage([(DescriptiveField.Title, FieldValue.FromText("B"))]);
        var stagedTwice = fixture.Stage([(DescriptiveField.Title, FieldValue.FromText("C"))]);

        Assert.DoesNotContain(stagedOnce, Metadata.Runs);
        Assert.Same(stagedTwice, Metadata.GetStagedRun(AnalyzerKeys.Describer));

        fixture.Run([(DescriptiveField.Title, FieldValue.FromText("D"))]);

        Assert.Null(Metadata.GetStagedRun(AnalyzerKeys.Describer));
        Assert.DoesNotContain(stagedTwice, Metadata.Runs);
        Assert.DoesNotContain(Metadata.AiValues, value => value.RunId == stagedTwice.Id);
    }

    [Fact]
    public void Retention_NeverPrunesTheStagedRun()
    {
        fixture.Run([(DescriptiveField.Title, FieldValue.FromText("A"))], retained: 0);
        var staged = fixture.Stage([(DescriptiveField.OcrText, FieldValue.FromText("x"))], analyzer: AnalyzerKeys.Ocr);
        fixture.Run([(DescriptiveField.OcrText, FieldValue.FromText("y"))], retained: 0, analyzer: AnalyzerKeys.Describer);

        Assert.Contains(staged, Metadata.Runs);
    }

    [Fact]
    public void ResolveStagedRun_NothingApproved_DiscardsTheRun()
    {
        fixture.Run([(DescriptiveField.Title, FieldValue.FromText("Beach"))]);
        var staged = fixture.Stage([(DescriptiveField.Title, FieldValue.FromText("Beach day"))]);

        var approved = Metadata.ResolveStagedRun(staged.Id, new StagedRunDecision([], [DescriptiveField.Title], [], []), 1, fixture.Tick());

        Assert.False(approved);
        Assert.DoesNotContain(staged, Metadata.Runs);
        Assert.Null(Metadata.GetUserValue(DescriptiveField.Title));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public void ResolveStagedRun_Mixed_ApprovesTheRunAndPinsWhatIsKept(int retained)
    {
        var current = fixture.Run(
            [(DescriptiveField.Title, FieldValue.FromText("Beach")), (DescriptiveField.Summary, FieldValue.FromText("Calm")), (DescriptiveField.Description, FieldValue.FromText("Old"))],
            ["sea", "sand"]);
        Metadata.EditValue(DescriptiveField.Description, FieldValue.FromText("Mine"), fixture.Tick());
        var staged = fixture.Stage(
            [(DescriptiveField.Title, FieldValue.FromText("Beach day")), (DescriptiveField.Summary, FieldValue.FromText("Windy")), (DescriptiveField.Description, FieldValue.FromText("New"))],
            ["dog", "sand"]);
        var decision = new StagedRunDecision([DescriptiveField.Title, DescriptiveField.Description], [DescriptiveField.Summary], [], [Sea, Dog]);

        Assert.True(Metadata.ResolveStagedRun(staged.Id, decision, retained, fixture.Tick()));

        Assert.Same(staged, Metadata.GetActiveRun(AnalyzerKeys.Describer));
        Assert.Equal("Beach day", Metadata.GetEffectiveValue(DescriptiveField.Title)!.Value.Text);
        Assert.Null(Metadata.GetUserValue(DescriptiveField.Title));
        var summary = Metadata.GetUserValue(DescriptiveField.Summary)!;
        Assert.Equal(("Calm", UserValueOrigin.Accepted, current.Id, false), (summary.Value.Text, summary.Origin, summary.AcceptedFrom!.RunId, summary.HasNewAiSuggestion));
        var description = Metadata.GetUserValue(DescriptiveField.Description)!;
        Assert.Equal(("New", UserValueOrigin.Accepted, staged.Id), (description.Value.Text, description.Origin, description.AcceptedFrom!.RunId));
        Assert.Equal(["sand", "sea"], Metadata.GetEffectiveTags().Select(tag => tag.Tag.Value).Order(StringComparer.Ordinal));
        Assert.Contains(Metadata.Rejections, rejection => rejection.Tag == Dog);
        Assert.False(Metadata.HasNewAiSuggestions);
    }

    [Fact]
    public void ResolveStagedRun_NotStaged_Throws()
    {
        var run = fixture.Run([(DescriptiveField.Title, FieldValue.FromText("Beach"))]);

        Assert.Throws<InvalidOperationException>(() => Metadata.ResolveStagedRun(run.Id, new StagedRunDecision([DescriptiveField.Title], [], [], []), 1, fixture.Tick()));
    }

    [Fact]
    public void CompareRuns_WithAStagedRun_ComparesItWithTheCurrentRun()
    {
        fixture.Run([(DescriptiveField.Title, FieldValue.FromText("Beach"))], ["sea"]);
        var active = fixture.Run([(DescriptiveField.Title, FieldValue.FromText("Beach"))], ["sea"]);
        var staged = fixture.Stage([(DescriptiveField.Title, FieldValue.FromText("Beach day"))], ["dog"]);

        var comparison = Metadata.CompareRuns()!;

        Assert.True(comparison.IsStaged);
        var pair = Assert.Single(comparison.Runs);
        Assert.Equal((staged, active), (pair.NewRun, pair.PreviousRun));
        var title = Assert.Single(comparison.Fields);
        Assert.True(title.IsChanged);
        Assert.Equal("Beach", title.Current!.Text);
        Assert.Equal([FieldResolution.AcceptNew, FieldResolution.KeepCurrent], title.Resolutions);
        Assert.Equal([(Dog, TagChange.Added), (Sea, TagChange.Removed)], comparison.Tags.Select(chip => (chip.Tag, chip.Change)).OrderBy(chip => chip.Tag.Value));
    }

    [Fact]
    public void CompareRuns_StagedFieldWithoutCurrentValue_OffersOnlyApprove()
    {
        fixture.Run([(DescriptiveField.Title, FieldValue.FromText("Beach"))]);
        fixture.Stage([(DescriptiveField.Title, FieldValue.FromText("Beach")), (DescriptiveField.Summary, FieldValue.FromText("New"))]);

        var summary = Metadata.CompareRuns()!.Fields.Single(row => row.Field == DescriptiveField.Summary);

        Assert.Equal([FieldResolution.AcceptNew], summary.Resolutions);
    }

    [Fact]
    public void CompareRuns_StagedRunDropsAUserOwnedValue_OffersOnlyKeepCurrent()
    {
        fixture.Run([(DescriptiveField.Title, FieldValue.FromText("Beach")), (DescriptiveField.Description, FieldValue.FromText("Old"))]);
        Metadata.EditValue(DescriptiveField.Description, FieldValue.FromText("Mine"), fixture.Tick());
        fixture.Stage([(DescriptiveField.Title, FieldValue.FromText("Beach day"))]);

        var description = Metadata.CompareRuns()!.Fields.Single(row => row.Field == DescriptiveField.Description);

        Assert.True(description.IsChanged);
        Assert.Equal([FieldResolution.KeepCurrent], description.Resolutions);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void CompareRuns_StagedRunDropsAUserTag_IsDecidableOnlyWhenTheUserAcceptedIt(bool accepted, bool decidable)
    {
        fixture.Run([], ["sea"]);
        if (accepted)
        {
            Metadata.AcceptTag(Sea, fixture.Tick());
        }
        else
        {
            Metadata.AddTag(Sea, fixture.Tick());
        }

        fixture.Stage([]);

        var chip = Assert.Single(Metadata.CompareRuns()!.Tags);
        Assert.Equal(TagChange.Removed, chip.Change);
        Assert.Equal(decidable, chip.IsDecidable);
    }

    [Fact]
    public void ResolveStagedRun_KeepCurrent_PinsTheValueTheItemShows_FromAnotherAnalyzer()
    {
        fixture.Run([(DescriptiveField.Title, FieldValue.FromText("Beach")), (DescriptiveField.Summary, FieldValue.FromText("Calm"))]);
        var ocr = fixture.Run([(DescriptiveField.Title, FieldValue.FromText("EXIT"))], analyzer: AnalyzerKeys.Ocr);
        var staged = fixture.Stage([(DescriptiveField.Title, FieldValue.FromText("Beach day")), (DescriptiveField.Summary, FieldValue.FromText("Windy"))]);
        Assert.Equal("EXIT", Metadata.GetEffectiveValue(DescriptiveField.Title)!.Value.Text);

        Assert.True(Metadata.ResolveStagedRun(staged.Id, new StagedRunDecision([DescriptiveField.Summary], [DescriptiveField.Title], [], []), 1, fixture.Tick()));

        var title = Metadata.GetUserValue(DescriptiveField.Title)!;
        Assert.Equal(("EXIT", UserValueOrigin.Accepted, ocr.Id), (title.Value.Text, title.Origin, title.AcceptedFrom!.RunId));
        Assert.Equal("Windy", Metadata.GetEffectiveValue(DescriptiveField.Summary)!.Value.Text);
    }
}
