using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Ui.ViewModels.Details;
using MediaFileClassifier.UseCases.Metadata;

namespace MediaFileClassifier.Ui.Tests.Details;

/// <summary>
/// Tests for the confidence dot and the low-confidence highlight in the metadata editor (E08-S05-T02).
/// </summary>
public sealed class ConfidenceIndicatorTests
{
    private static readonly DateTimeOffset At = new(2026, 3, 4, 10, 0, 0, TimeSpan.Zero);

    private readonly Id<ModelRegistration> model = Id<ModelRegistration>.New();
    private readonly MetadataEditorSender sender = new();

    [Theory]
    [InlineData(null, 0.5, ConfidenceLevel.None)]
    [InlineData(0.9, 0.5, ConfidenceLevel.High)]
    [InlineData(0.8, 0.5, ConfidenceLevel.High)]
    [InlineData(0.79, 0.5, ConfidenceLevel.Medium)]
    [InlineData(0.5, 0.5, ConfidenceLevel.Medium)]
    [InlineData(0.49, 0.5, ConfidenceLevel.Low)]
    [InlineData(0.85, 0.9, ConfidenceLevel.Low)]
    [InlineData(0.0, 0.0, ConfidenceLevel.Medium)]
    public void Of_MapsAScoreToItsLevel(double? score, double threshold, ConfidenceLevel expected) =>
        Assert.Equal(expected, ConfidenceLevels.Of(score, threshold));

    [Fact]
    public async Task Load_LowConfidenceAiValue_ShowsTheDotAndHighlight_WithTheLevelPercentAndModel()
    {
        var editor = await ShowAsync(Field(DescriptiveField.Title, MetadataSource.AI, 0.32));

        var field = editor.Descriptive[0];
        Assert.Equal(ConfidenceLevel.Low, field.ConfidenceLevel);
        Assert.True(field.ShowsConfidence);
        Assert.True(field.IsLowConfidence);
        Assert.Equal("Confidence: low, 32%. Reported by describe-2.", field.ConfidenceTip);
        Assert.Contains("Confidence: low, 32%", field.AccessibleName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Load_HighConfidenceAiValue_ShowsTheDotWithoutTheHighlight()
    {
        var editor = await ShowAsync(Field(DescriptiveField.Title, MetadataSource.AI, 0.93));

        var field = editor.Descriptive[0];
        Assert.True(field.ShowsConfidence);
        Assert.False(field.IsLowConfidence);
        Assert.Equal(ConfidenceLevel.High, field.ConfidenceLevel);
    }

    [Fact]
    public async Task Load_AiValueWithoutAScore_HasNoMarkAtAll()
    {
        var editor = await ShowAsync(Field(DescriptiveField.Title, MetadataSource.AI, null));

        var field = editor.Descriptive[0];
        Assert.False(field.ShowsConfidence);
        Assert.False(field.IsLowConfidence);
        Assert.Equal(string.Empty, field.ConfidenceTip);
        Assert.Equal(field.Label, field.AccessibleName);
    }

    [Fact]
    public async Task Load_UserValue_HasNoDotEvenWithAScoreBehindIt()
    {
        var editor = await ShowAsync(Field(DescriptiveField.Title, MetadataSource.User, 0.2, UserValueOrigin.Edited));

        Assert.False(editor.Descriptive[0].ShowsConfidence);
    }

    [Fact]
    public async Task EditingTheValue_RemovesTheDotAndHighlight()
    {
        var editor = await ShowAsync(Field(DescriptiveField.Title, MetadataSource.AI, 0.32));

        editor.Descriptive[0].Text = "My own title";

        Assert.False(editor.Descriptive[0].ShowsConfidence);
        Assert.False(editor.Descriptive[0].IsLowConfidence);
    }

    [Theory]
    [InlineData(0.4, 0.3, ConfidenceLevel.Medium, false)]
    [InlineData(0.4, 0.6, ConfidenceLevel.Low, true)]
    public async Task Load_FollowsTheLibraryThreshold(double score, double threshold, ConfidenceLevel expected, bool low)
    {
        var editor = await ShowAsync(Field(DescriptiveField.Title, MetadataSource.AI, score), threshold);

        Assert.Equal(expected, editor.Descriptive[0].ConfidenceLevel);
        Assert.Equal(low, editor.Descriptive[0].IsLowConfidence);
    }

    [Fact]
    public async Task Tags_AiTagsCarryTheirOwnDot_AndUserTagsAndUnscoredTagsCarryNone()
    {
        var fields = DescriptiveFields.All.Select(f => new FieldMetadataView(f, null, null, null, null, null)).ToArray();
        sender.View = new ItemMetadataView(
            MetadataEditorTestData.ItemId,
            fields,
            [
                Tag("sunset", MetadataSource.AI, 0.32),
                Tag("beach", MetadataSource.AI, 0.95),
                Tag("dog", MetadataSource.AI, null),
                Tag("mine", MetadataSource.User, 0.1),
            ],
            [],
            false)
        {
            ModelNames = new Dictionary<Id<ModelRegistration>, string> { [model] = "describe-2" },
        };
        var editor = new MetadataEditorViewModel(sender, TestLocalizer.EnUs());
        await editor.LoadAsync(MetadataEditorTestData.ItemId);

        var sunset = editor.Tags.Single(chip => chip.Text == "sunset");
        Assert.True(sunset.IsLowConfidence);
        Assert.Equal("sunset, Confidence: low, 32%. Reported by describe-2.", sunset.AccessibleName);
        Assert.Equal(ConfidenceLevel.High, editor.Tags.Single(chip => chip.Text == "beach").ConfidenceLevel);
        Assert.False(editor.Tags.Single(chip => chip.Text == "dog").ShowsConfidence);
        Assert.False(editor.Tags.Single(chip => chip.Text == "mine").ShowsConfidence);
    }

    private async Task<MetadataEditorViewModel> ShowAsync(FieldMetadataView field, double? threshold = null)
    {
        var fields = DescriptiveFields.All.Select(f => new FieldMetadataView(f, null, null, null, null, null)).ToArray();
        fields[(int)field.Field] = field;
        sender.View = new ItemMetadataView(MetadataEditorTestData.ItemId, fields, [], [], false)
        {
            ModelNames = new Dictionary<Id<ModelRegistration>, string> { [model] = "describe-2" },
            ConfidenceThreshold = threshold ?? 0.5,
        };
        var editor = new MetadataEditorViewModel(sender, TestLocalizer.EnUs());
        await editor.LoadAsync(MetadataEditorTestData.ItemId);
        return editor;
    }

    private FieldMetadataView Field(DescriptiveField field, MetadataSource source, double? confidence, UserValueOrigin? origin = null)
    {
        var value = FieldValue.FromText("A value");
        var run = Id<AnalysisRun>.New();
        var resolved = new ResolvedField(field, value, source, origin, run, model, confidence, At, null);
        UserFieldValue? user = origin == UserValueOrigin.Edited ? UserFieldValue.Edited(MetadataEditorTestData.ItemId, field, value, At) : null;
        return new FieldMetadataView(field, resolved, user, null, null, null);
    }

    private TagMetadataView Tag(string text, MetadataSource source, double? confidence) =>
        new(new ResolvedTag(TagName.From(text), source, null, Id<AnalysisRun>.New(), model, confidence), null);
}
