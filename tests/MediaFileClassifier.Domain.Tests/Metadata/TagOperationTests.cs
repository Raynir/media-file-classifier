using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;

namespace MediaFileClassifier.Domain.Tests.Metadata;

/// <summary>
/// Tests for library-wide tag operations on one item (E07-S05-T02, D1175, D1176): provenance, duplicates, rejections and
/// suggestions.
/// </summary>
public sealed class TagOperationTests
{
    private readonly ItemMetadataFixture fixture = new();

    private ItemMetadata Metadata => fixture.Metadata;

    [Fact]
    public void ReplaceTags_KeepsEachLayersSourceAndProvenance()
    {
        var (run, _) = fixture.Analyze(null, ["puppy", "grass"]);
        Metadata.AcceptTag(TagName.From("grass"), fixture.Tick());
        Metadata.SetTechnicalTags([TagName.From("doggy")], TagRuleSet.Empty, fixture.Tick());

        Assert.True(Metadata.ReplaceTags(Names("puppy", "doggy", "grass"), TagName.From("dog"), null));

        Assert.Equal(["dog"], fixture.EffectiveTags());
        var user = Assert.Single(Metadata.Tags, tag => tag.Source == MetadataSource.User);
        Assert.Equal(UserValueOrigin.Accepted, user.Origin);
        Assert.Equal(run.Id, user.AcceptedFrom!.RunId);
        Assert.Equal(run.Id, Assert.Single(Metadata.Tags, tag => tag.Source == MetadataSource.AI).RunId);
        Assert.Single(Metadata.Tags, tag => tag.Source == MetadataSource.Technical);
        Assert.All(Metadata.Tags, tag => Assert.Equal("собака", tag.OtherForm));
    }

    [Fact]
    public void ReplaceTags_WhereALayerHasTheTargetAlready_KeepsOne()
    {
        fixture.Analyze(null, ["puppy", "dog"]);
        Metadata.AddTag(TagName.From("puppy"), fixture.Tick());

        Metadata.ReplaceTags(Names("puppy"), TagName.From("dog"), "пёс");

        Assert.Single(Metadata.Tags, tag => tag.Source == MetadataSource.AI);
        Assert.Single(Metadata.Tags, tag => tag.Source == MetadataSource.User);
        Assert.Equal(MetadataSource.User, Assert.Single(Metadata.GetEffectiveTags()).Source);
        Assert.Equal("пёс", Metadata.GetEffectiveTags()[0].OtherForm);
    }

    [Fact]
    public void ReplaceTags_RewritesThePreviousRun_SoTheNextAnalysisSuggestsNothing()
    {
        fixture.Analyze(null, ["puppy"]);
        fixture.Analyze(null, ["puppy"]);

        Metadata.ReplaceTags(Names("puppy"), TagName.From("dog"), null);
        Assert.All(Metadata.Tags, tag => Assert.Equal("dog", tag.Tag.Value));
        Assert.Equal(2, Metadata.Tags.Count);

        fixture.Analyze(null, ["dog"]);
        Assert.Empty(Metadata.TagSuggestions);
    }

    [Fact]
    public void ReplaceTags_WhereTheSourceWasRejected_LeavesTheItemAlone()
    {
        fixture.Analyze(null, ["puppy"]);
        Metadata.RejectTag(TagName.From("puppy"), fixture.Tick());

        Assert.False(Metadata.ReplaceTags(Names("puppy"), TagName.From("dog"), null));

        Assert.Empty(Metadata.GetEffectiveTags());
        Assert.Equal("puppy", Assert.Single(Metadata.Tags).Tag.Value);
        Assert.Single(Metadata.Rejections);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReplaceTags_WhereTheTargetWasRejected_KeepsItHidden(bool isUserTag)
    {
        fixture.Analyze(null, isUserTag ? ["dog"] : ["puppy", "dog"]);
        Metadata.RejectTag(TagName.From("dog"), fixture.Tick());
        if (isUserTag)
        {
            Metadata.AddTag(TagName.From("puppy"), fixture.Tick());
        }

        Assert.True(Metadata.ReplaceTags(Names("puppy"), TagName.From("dog"), null));

        Assert.Empty(Metadata.GetEffectiveTags());
        Assert.Equal("dog", Assert.Single(Metadata.Rejections).Tag.Value);
    }

    [Fact]
    public void ReplaceTags_WithOnlyANewSpelling_ChangesItAndKeepsTheForm()
    {
        fixture.Analyze(null, ["dog"]);

        Assert.True(Metadata.ReplaceTags(Names("dog"), TagName.From("Dog"), null));
        Assert.Equal("Dog", Assert.Single(Metadata.Tags).Tag.Value);
        Assert.False(Metadata.ReplaceTags(Names("dog"), TagName.From("Dog"), null));
    }

    [Fact]
    public void ReplaceTags_MovesASuggestion_OnlyWhileTheTargetIsNews()
    {
        fixture.Analyze(null, ["grass"]);
        fixture.Analyze(null, ["grass", "puppy"]);
        Assert.Single(Metadata.TagSuggestions);

        Metadata.ReplaceTags(Names("puppy"), TagName.From("dog"), null);
        Assert.Equal("dog", Assert.Single(Metadata.TagSuggestions).Tag.Value);

        Metadata.ReplaceTags(Names("dog"), TagName.From("grass"), null);
        Assert.Empty(Metadata.TagSuggestions);
    }

    [Fact]
    public void ReplaceTags_MovesARemovedSuggestion_UnlessTheRunGivesTheTarget()
    {
        fixture.Analyze(null, ["puppy"]);
        Metadata.AcceptTag(TagName.From("puppy"), fixture.Tick());
        fixture.Analyze(null, ["dog"]);
        Metadata.DismissTagSuggestion(TagName.From("dog"));
        Assert.Equal(TagSuggestionKind.Removed, Assert.Single(Metadata.TagSuggestions).Kind);

        Metadata.ReplaceTags(Names("puppy"), TagName.From("dog"), null);

        Assert.Empty(Metadata.TagSuggestions);
        Assert.Equal(["dog"], fixture.EffectiveTags());
    }

    [Fact]
    public void DeleteTags_RemovesEveryLayerAndRun_AndKeepsTheRejection()
    {
        fixture.Analyze(null, ["puppy", "grass"]);
        fixture.Analyze(null, ["puppy", "blurry"]);
        Metadata.AddTag(TagName.From("Puppy"), fixture.Tick());
        Metadata.RejectTag(TagName.From("blurry"), fixture.Tick());
        Metadata.SetTechnicalTags([TagName.From("puppy")], TagRuleSet.Empty, fixture.Tick());

        Assert.True(Metadata.DeleteTags(Names("puppy", "blurry")));

        Assert.Equal("grass", Assert.Single(Metadata.Tags).Tag.Value);
        Assert.Empty(Metadata.TagSuggestions);
        Assert.Equal("blurry", Assert.Single(Metadata.Rejections).Tag.Value);
        Assert.False(Metadata.DeleteTags(Names("puppy", "blurry")));
    }

    [Fact]
    public void Merge_IsPutBackWhole_FromItsCapturedLayers()
    {
        fixture.Analyze(null, ["puppy", "dog"]);
        fixture.Analyze(null, ["puppy"]);
        Metadata.AddTag(TagName.From("puppy"), fixture.Tick());
        var expected = Describe();
        var before = MetadataSnapshot.Of(Metadata, keepTagLayers: true);

        Metadata.ReplaceTags(Names("puppy"), TagName.From("dog"), null);
        foreach (var change in before.ChangesTo(MetadataSnapshot.Of(Metadata, keepTagLayers: true)))
        {
            Metadata.RestoreTagLayers(change.Key, change.TagLayers);
        }

        Assert.Equal(expected, Describe());
    }

    [Fact]
    public void SetTechnicalTags_FollowsTheRules()
    {
        var rules = TagRuleSet.Empty.Merge(Names("puppy"), TagName.From("dog"), null, fixture.Now).Block(Names("blurry"), fixture.Now);

        Metadata.SetTechnicalTags(Names("puppy", "Dog", "blurry", "Beach"), rules, fixture.Tick());

        Assert.Equal(["Beach", "Dog"], fixture.EffectiveTags());
    }

    private static TagName[] Names(params string[] names) => [.. names.Select(TagName.From)];

    private string[] Describe() => [.. Metadata.Tags.Select(tag => $"{tag.Tag} {tag.Source} {tag.RunId} {tag.Origin}").Order(StringComparer.Ordinal)];
}
