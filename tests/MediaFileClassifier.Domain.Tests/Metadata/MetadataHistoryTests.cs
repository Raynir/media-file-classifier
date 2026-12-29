using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;

namespace MediaFileClassifier.Domain.Tests.Metadata;

/// <summary>
/// The parts of the edit history that need no library (MFC-527, MFC-1226).
/// </summary>
public sealed class MetadataHistoryTests
{
    private static readonly MetadataKey Title = MetadataKey.Of(DescriptiveField.Title);
    private static readonly MetadataKey Cat = MetadataKey.Of(TagName.From("cat"));

    private readonly ItemMetadataFixture fixture = new();

    [Fact]
    public void Keys_KeepWhatTheyName()
    {
        var custom = Guid.NewGuid();

        Assert.Equal(DescriptiveField.Title, MetadataKey.Parse(Title.Value).Field);
        Assert.Equal(TagName.From("CAT"), MetadataKey.Parse(Cat.Value).Tag);
        Assert.Equal(custom, MetadataKey.Parse(MetadataKey.OfCustomField(custom).Value).CustomField);
        Assert.Equal((null, null, null), (Cat.Field, Title.Tag, Title.CustomField));
        Assert.Equal(Cat, MetadataKey.Of(TagName.From("Cat")));
    }

    // The names are stored in libraries. Add new ones; never rename these.
    [Fact]
    public void FieldKeys_AreTheStoredNames() => Assert.Equal(
        ["field:Title", "field:Description", "field:Summary", "field:Notes", "field:OcrText", "field:Transcript", "field:Objects", "field:Scenes", "field:Actions", "field:Emotions", "field:People"],
        Enum.GetValues<DescriptiveField>().Select(field => MetadataKey.Of(field).Value));

    // Stored in libraries, so these numbers may never change.
    [Fact]
    public void Fingerprint_IsTheSameOnEveryRun_AndTellsStatesApart()
    {
        MetadataState[] states =
        [
            MetadataState.None,
            new(MetadataChangeSource.Edited, FieldValue.FromText("a")),
            new(MetadataChangeSource.AI, FieldValue.FromText("a")),
            new(MetadataChangeSource.Edited, FieldValue.FromText("A")),
            new(MetadataChangeSource.Edited, FieldValue.FromList(["a"])),
            new(MetadataChangeSource.Edited, FieldValue.FromList(["a", "b"])),
            new(MetadataChangeSource.Edited, FieldValue.FromList(["ab"])),
        ];

        Assert.Equal(states.Length, states.Select(state => state.Fingerprint).Distinct().Count());
        Assert.Equal(0, states[0].Fingerprint);
        Assert.Equal(-2247561194846658570, states[1].Fingerprint);
    }

    [Fact]
    public void Snapshot_GivesOnlyWhatChanged_WithItsSource()
    {
        fixture.Analyze("Old", ["cat", "dog"]);
        var before = MetadataSnapshot.Of(fixture.Metadata);
        fixture.Metadata.EditValue(DescriptiveField.Title, FieldValue.FromText("New"), fixture.Tick());
        fixture.Metadata.RejectTag(TagName.From("cat"), fixture.Tick());

        var changes = before.ChangesTo(MetadataSnapshot.Of(fixture.Metadata)).ToDictionary(change => change.Key);

        Assert.Equal(2, changes.Count);
        Assert.Equal((MetadataChangeSource.AI, "Old"), (changes[Title].Before.Source, changes[Title].Before.Value?.Text));
        Assert.Equal((MetadataChangeSource.Edited, "New"), (changes[Title].After.Source, changes[Title].After.Value?.Text));
        Assert.Equal((MetadataChangeSource.AI, MetadataChangeSource.Rejected), (changes[Cat].Before.Source, changes[Cat].After.Source));
        Assert.Empty(before.ChangesTo(before));
    }

    [Fact]
    public void RestoreState_FollowsTheAIAgain_WhenItStillGivesTheValue()
    {
        fixture.Analyze("From AI", ["cat"]);
        var before = MetadataSnapshot.Of(fixture.Metadata);
        fixture.Metadata.EditValue(DescriptiveField.Title, FieldValue.FromText("Mine"), fixture.Tick());
        fixture.Metadata.RejectTag(TagName.From("cat"), fixture.Tick());

        fixture.Metadata.RestoreState(Title, before[Title], fixture.Tick());
        fixture.Metadata.RestoreState(Cat, before[Cat], fixture.Tick());

        Assert.Empty(before.ChangesTo(MetadataSnapshot.Of(fixture.Metadata)));
        Assert.Empty(fixture.Metadata.Rejections);
        fixture.Analyze("Next", []);
        Assert.Equal("Next", fixture.EffectiveTitle());
    }

    [Fact]
    public void RestoreState_MakesTheValueTheUsersOwn_WhenTheAIGivesAnother()
    {
        fixture.Analyze("One", ["cat"]);
        var before = MetadataSnapshot.Of(fixture.Metadata);
        fixture.Analyze("Two", []);

        fixture.Metadata.RestoreState(Title, before[Title], fixture.Tick());
        fixture.Metadata.RestoreState(Cat, before[Cat], fixture.Tick());

        Assert.Equal("One", fixture.EffectiveTitle());
        Assert.Equal(["cat"], fixture.EffectiveTags());
        fixture.Analyze("Three", ["dog"]);
        Assert.Equal("One", fixture.EffectiveTitle());
        Assert.Equal(["cat", "dog"], fixture.EffectiveTags());
    }

    [Fact]
    public void RestoreState_ToNothing_HidesWhatTheAIGives()
    {
        var before = MetadataSnapshot.Of(fixture.Metadata);
        fixture.Analyze("One", ["cat"]);

        fixture.Metadata.RestoreState(Title, before[Title], fixture.Tick());
        fixture.Metadata.RestoreState(Cat, before[Cat], fixture.Tick());

        Assert.True(string.IsNullOrEmpty(fixture.EffectiveTitle()));
        Assert.Empty(fixture.EffectiveTags());
    }

    [Fact]
    public void RestoreState_OfARejectedTag_RejectsItAgain()
    {
        fixture.Analyze(null, ["cat"]);
        fixture.Metadata.RejectTag(TagName.From("cat"), fixture.Tick());
        var before = MetadataSnapshot.Of(fixture.Metadata);
        fixture.Metadata.AddTag(TagName.From("cat"), fixture.Tick());

        fixture.Metadata.RestoreState(Cat, before[Cat], fixture.Tick());

        Assert.Empty(before.ChangesTo(MetadataSnapshot.Of(fixture.Metadata)));
    }

    [Fact]
    public void RestoreTagLayers_DropsRowsOfRunsThatAreGone_AndMovesTheActiveOne()
    {
        fixture.Analyze(null, ["cat"]);
        var layers = fixture.Metadata.CaptureTagLayers()[Cat];
        fixture.Metadata.RestoreTagLayers(Cat, null);
        Assert.Empty(fixture.EffectiveTags());
        var (active, _) = fixture.Analyze(null, [], retainedPreviousRuns: 0);

        fixture.Metadata.RestoreTagLayers(Cat, layers);

        var tag = Assert.Single(fixture.Metadata.Tags);
        Assert.Equal((active.Id, MetadataSource.AI), (tag.RunId, tag.Source));
    }

    [Fact]
    public void ACustomField_IsRestored_AndCleared()
    {
        var field = Id<CustomField>.New();
        var key = MetadataKey.OfCustomField(field.Value);

        fixture.Metadata.RestoreState(key, new MetadataState(MetadataChangeSource.Edited, CustomFieldValue.FromText("Rome").ToLogValue()), fixture.Tick());
        Assert.Equal("Rome", fixture.Metadata.GetCustomValue(field)?.Text);

        fixture.Metadata.RestoreState(key, MetadataState.None, fixture.Tick());
        Assert.Null(fixture.Metadata.GetCustomValue(field));
    }
}
