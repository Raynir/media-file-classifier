using MediaFileClassifier.Domain.Metadata;

namespace MediaFileClassifier.Domain.Tests.Metadata;

/// <summary>
/// Tests for <see cref="ItemMetadata.AcceptRunValue"/> and <see cref="ItemMetadata.AcceptRunTag"/> (E08-S06-T02).
/// </summary>
public sealed class RunResolutionTests
{
    private readonly ComparisonFixture fixture = new();

    private ItemMetadata Metadata => fixture.Metadata;

    [Fact]
    public void AcceptRunValue_OfThePreviousRun_ReplacesAnEditedValue_WithItsProvenance()
    {
        var first = fixture.Run([(DescriptiveField.Title, FieldValue.FromText("Beach"))]);
        Metadata.EditValue(DescriptiveField.Title, FieldValue.FromText("Mine"), fixture.Tick());
        fixture.Run([(DescriptiveField.Title, FieldValue.FromText("Beach day"))]);

        Metadata.AcceptRunValue(DescriptiveField.Title, first.Id, fixture.Tick());

        var user = Metadata.GetUserValue(DescriptiveField.Title)!;
        Assert.Equal(("Beach", UserValueOrigin.Accepted, first.ToReference(), false), (user.Value.Text, user.Origin, user.AcceptedFrom, user.HasNewAiSuggestion));
        Assert.False(Metadata.HasNewAiSuggestions);
    }

    [Fact]
    public void AcceptRunValue_RunWithoutTheField_Throws()
    {
        var run = fixture.Run([(DescriptiveField.Title, FieldValue.FromText("Beach"))]);

        Assert.Throws<InvalidOperationException>(() => Metadata.AcceptRunValue(DescriptiveField.Summary, run.Id, fixture.Tick()));
    }

    [Fact]
    public void AcceptRunTag_OfThePreviousRun_LiftsATombstone_WithItsProvenance()
    {
        var first = fixture.Run([], ["sea"]);
        Metadata.RejectTag(TagName.From("sea"), fixture.Tick());
        fixture.Run([], []);

        Metadata.AcceptRunTag(TagName.From("sea"), first.Id, fixture.Tick());

        var sea = Assert.Single(Metadata.GetEffectiveTags());
        Assert.Equal((MetadataSource.User, UserValueOrigin.Accepted, first.Id), (sea.Source, sea.Origin, sea.RunId));
        Assert.Empty(Metadata.Rejections);
        Assert.Single(Metadata.Tags, tag => tag.Source == MetadataSource.User);
    }

    [Fact]
    public void AcceptRunTag_RunWithoutTheTag_Throws()
    {
        var run = fixture.Run([], ["sea"]);

        Assert.Throws<InvalidOperationException>(() => Metadata.AcceptRunTag(TagName.From("dog"), run.Id, fixture.Tick()));
    }
}
