using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Metadata;

namespace MediaFileClassifier.Domain.Tests.Metadata;

/// <summary>
/// Tests for <see cref="ItemMetadata.CompareRuns"/> (E08-S06-T01): every field type is compared correctly.
/// </summary>
public sealed class RunComparisonTests
{
    private readonly ComparisonFixture fixture = new();

    private ItemMetadata Metadata => fixture.Metadata;

    [Fact]
    public void NoRun_HasNoComparison()
    {
        Assert.Null(Metadata.CompareRuns());
    }

    [Fact]
    public void SameRuns_HaveNoDifferences()
    {
        fixture.Run(Values(("Title", "Beach")), ["sea"]);
        fixture.Run(Values(("Title", "Beach")), ["sea"]);

        var comparison = Metadata.CompareRuns()!;

        Assert.False(comparison.HasDifferences);
        Assert.False(Assert.Single(comparison.Fields).IsChanged);
        Assert.Equal(["sea"], comparison.UnchangedTags.Select(tag => tag.Value));
    }

    [Theory]
    [InlineData(DescriptiveField.Title)]
    [InlineData(DescriptiveField.Description)]
    [InlineData(DescriptiveField.Summary)]
    [InlineData(DescriptiveField.Transcript)]
    public void TextField_ChangedValue_IsChanged_WithBothValues(DescriptiveField field)
    {
        var first = fixture.Run([(field, FieldValue.FromText("Two people"))]);
        var second = fixture.Run([(field, FieldValue.FromText("Two people and a dog"))]);

        var row = Assert.Single(Metadata.CompareRuns()!.Fields);

        Assert.Equal((field, "Two people", "Two people and a dog"), (row.Field, row.Previous!.Text, row.New!.Text));
        Assert.Equal((first.Id, second.Id), (row.Runs.PreviousRun!.Id, row.Runs.NewRun.Id));
        Assert.True(row.IsChanged);
        Assert.Null(row.UserValue);
        Assert.Equal([FieldResolution.AcceptNew, FieldResolution.RestorePrevious], row.Resolutions);
    }

    [Theory]
    [InlineData(DescriptiveField.Objects)]
    [InlineData(DescriptiveField.Scenes)]
    [InlineData(DescriptiveField.Actions)]
    [InlineData(DescriptiveField.Emotions)]
    [InlineData(DescriptiveField.People)]
    public void ListField_ComparesEntries_OrderAndContent(DescriptiveField field)
    {
        fixture.Run([(field, FieldValue.FromList(["dog", "ball"]))]);
        fixture.Run([(field, FieldValue.FromList(["dog", "ball"]))]);
        Assert.False(Assert.Single(Metadata.CompareRuns()!.Fields).IsChanged);

        fixture.Run([(field, FieldValue.FromList(["dog", "frisbee"]))]);

        var row = Assert.Single(Metadata.CompareRuns()!.Fields);
        Assert.True(row.IsChanged);
        Assert.Equal(["dog", "ball"], row.Previous!.Items);
        Assert.Equal(["dog", "frisbee"], row.New!.Items);
    }

    [Fact]
    public void FieldOnlyInOneRun_IsChanged_WithTheOtherSideMissing()
    {
        fixture.Run(Values(("Title", "Beach"), ("Summary", "Sunny")));
        fixture.Run(Values(("Title", "Beach"), ("Description", "Waves")));

        var rows = Metadata.CompareRuns()!.Fields.ToDictionary(row => row.Field);

        Assert.Equal((null, "Waves"), (rows[DescriptiveField.Description].Previous?.Text, rows[DescriptiveField.Description].New?.Text));
        Assert.Equal(("Sunny", null), (rows[DescriptiveField.Summary].Previous?.Text, rows[DescriptiveField.Summary].New?.Text));
        Assert.True(rows[DescriptiveField.Description].IsChanged);
        Assert.True(rows[DescriptiveField.Summary].IsChanged);
        Assert.Equal([FieldResolution.RestorePrevious], rows[DescriptiveField.Summary].Resolutions);
        Assert.False(rows[DescriptiveField.Title].IsChanged);
    }

    [Fact]
    public void NotesField_IsNeverCompared()
    {
        fixture.Run(Values(("Title", "Beach")));
        Metadata.EditValue(DescriptiveField.Notes, FieldValue.FromText("mine"), fixture.Tick());
        fixture.Run(Values(("Title", "Beach day")));

        Assert.DoesNotContain(Metadata.CompareRuns()!.Fields, row => row.Field == DescriptiveField.Notes);
    }

    [Theory]
    [InlineData(UserValueOrigin.Edited)]
    [InlineData(UserValueOrigin.Accepted)]
    public void UserValue_IsShownWithItsOrigin_AndOffersKeepCurrent(UserValueOrigin origin)
    {
        fixture.Run(Values(("Title", "Beach")));
        if (origin == UserValueOrigin.Edited)
        {
            Metadata.EditValue(DescriptiveField.Title, FieldValue.FromText("Sunny day"), fixture.Tick());
        }
        else
        {
            Metadata.AcceptAiValue(DescriptiveField.Title, fixture.Tick());
        }

        fixture.Run(Values(("Title", "Beach day")));

        var row = Assert.Single(Metadata.CompareRuns()!.Fields);
        Assert.Equal(origin, row.UserValue!.Origin);
        Assert.True(row.HasSuggestion);
        Assert.True(row.IsChanged);
        Assert.Contains(FieldResolution.KeepCurrent, row.Resolutions);
        Assert.Equal(origin == UserValueOrigin.Edited, row.Resolutions.Contains(FieldResolution.RestorePrevious));
    }

    [Fact]
    public void UserValueWithSuggestion_RunsAgree_IsStillChanged()
    {
        fixture.Run(Values(("Title", "Beach")));
        Metadata.EditValue(DescriptiveField.Title, FieldValue.FromText("Sunny day"), fixture.Tick());
        fixture.Run(Values(("Title", "Beach day")));
        fixture.Run(Values(("Title", "Beach day")));

        var row = Assert.Single(Metadata.CompareRuns()!.Fields);

        Assert.Equal(row.Previous, row.New);
        Assert.True(row.HasSuggestion);
        Assert.True(row.IsChanged);
    }

    [Fact]
    public void PreviousRunNotKept_ShowsNoPrevious_AndNoRestore()
    {
        fixture.Run(Values(("Title", "Beach")));
        fixture.Run(Values(("Title", "Beach day")), retained: 0);

        var row = Assert.Single(Metadata.CompareRuns()!.Fields);

        Assert.False(row.IsPreviousKept);
        Assert.Null(row.Previous);
        Assert.False(row.IsChanged);
        Assert.DoesNotContain(FieldResolution.RestorePrevious, row.Resolutions);
    }

    [Fact]
    public void Tags_AddedAndRemoved_AgainstThePreviousRun()
    {
        fixture.Run([], ["beach", "sea"]);
        fixture.Run([], ["beach", "dog"]);

        var comparison = Metadata.CompareRuns()!;

        Assert.Equal(
            [("dog", TagChange.Added), ("sea", TagChange.Removed)],
            comparison.Tags.Select(tag => (tag.Tag.Value, tag.Change)));
        Assert.All(comparison.Tags, tag => Assert.True(tag.IsDecidable));
        Assert.Equal(["beach"], comparison.UnchangedTags.Select(tag => tag.Value));
        Assert.True(comparison.HasDifferences);
    }

    [Fact]
    public void Tags_UserOwnedWithoutSuggestion_AreForInformation_AndRejectedOnesAreLeftOut()
    {
        fixture.Run([], ["beach", "sea"]);
        Metadata.AddTag(TagName.From("dog"), fixture.Tick());
        Metadata.RejectTag(TagName.From("sea"), fixture.Tick());
        fixture.Run([], ["beach", "dog"]);

        var tag = Assert.Single(Metadata.CompareRuns()!.Tags);

        Assert.Equal(("dog", TagChange.Added, UserValueOrigin.Edited), (tag.Tag.Value, tag.Change, tag.UserOrigin));
        Assert.False(tag.IsDecidable);
    }

    [Fact]
    public void Tags_AcceptedTagDropped_CarriesItsRemovedSuggestion()
    {
        fixture.Run([], ["sea"]);
        Metadata.AcceptTag(TagName.From("sea"), fixture.Tick());
        fixture.Run([], []);

        var tag = Assert.Single(Metadata.CompareRuns()!.Tags);

        Assert.Equal((TagChange.Removed, UserValueOrigin.Accepted, TagSuggestionKind.Removed), (tag.Change, tag.UserOrigin, tag.Suggestion));
        Assert.True(tag.IsDecidable);
    }

    [Fact]
    public void EachField_IsComparedWithTheRunsOfItsAnalyzer()
    {
        fixture.Run(Values(("Title", "Beach")));
        var ocr = fixture.Run([(DescriptiveField.OcrText, FieldValue.FromText("EXIT"))], analyzer: AnalyzerKeys.Ocr);
        fixture.Run(Values(("Title", "Beach day")));

        var rows = Metadata.CompareRuns()!.Fields.ToDictionary(row => row.Field);

        Assert.Equal(AnalyzerKeys.Describer, rows[DescriptiveField.Title].Runs.Analyzer);
        Assert.True(rows[DescriptiveField.Title].IsChanged);
        Assert.Equal((AnalyzerKeys.Ocr, ocr.Id), (rows[DescriptiveField.OcrText].Runs.Analyzer, rows[DescriptiveField.OcrText].Runs.NewRun.Id));
        Assert.False(rows[DescriptiveField.OcrText].IsPreviousKept);
        Assert.Equal(2, Metadata.CompareRuns()!.Runs.Count);
    }

    private static (DescriptiveField, FieldValue)[] Values(params (string Field, string Text)[] values) =>
        [.. values.Select(value => (Enum.Parse<DescriptiveField>(value.Field), FieldValue.FromText(value.Text)))];
}
