using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;

namespace MediaFileClassifier.Domain.Tests.Metadata;

/// <summary>
/// Tests for merge choices, <see cref="MetadataMergeRecord"/> and <see cref="MetadataMergeRevert"/> (E12-S04-T07): what a
/// merge records and what an undo reverts.
/// </summary>
public sealed class MetadataMergeRevertTests
{
    private static readonly DescriptiveField Title = DescriptiveField.Title;
    private static readonly DescriptiveField Notes = DescriptiveField.Notes;

    private readonly ItemMetadataFixture keeperFixture = new();
    private readonly ItemMetadata first = new(Id<MediaItem>.New());
    private readonly ItemMetadata second = new(Id<MediaItem>.New());

    private ItemMetadata Keeper => keeperFixture.Metadata;

    private static DateTimeOffset Now => ItemMetadataFixture.Start;

    [Fact]
    public void Apply_ChoiceForAConflict_TakesThatMembersValue()
    {
        Keeper.EditValue(Title, FieldValue.FromText("Rex"), Now);
        first.EditValue(Title, FieldValue.FromText("Max"), Now);
        second.EditValue(Title, FieldValue.FromText("Bella"), Now);

        var outcome = MetadataMerge.Apply(Keeper, [first, second], Choice(Title, "Bella"), Now);

        Assert.Equal("Bella", keeperFixture.EffectiveTitle());
        Assert.Equal([Title], outcome.ChosenFields);
        Assert.True(outcome.Changed);
        Assert.Single(outcome.Conflicts);
    }

    [Fact]
    public void Apply_ChoiceWithAValueNoMemberHas_IsIgnored()
    {
        Keeper.EditValue(Title, FieldValue.FromText("Rex"), Now);
        first.EditValue(Title, FieldValue.FromText("Max"), Now);

        var outcome = MetadataMerge.Apply(Keeper, [first], Choice(Title, "Made up"), Now);

        Assert.Equal("Rex", keeperFixture.EffectiveTitle());
        Assert.Empty(outcome.ChosenFields);
    }

    [Fact]
    public void Apply_ChoiceForAFieldWithoutConflict_IsIgnored()
    {
        Keeper.EditValue(Title, FieldValue.FromText("Rex"), Now);
        first.EditValue(Notes, FieldValue.FromText("garden"), Now);

        var outcome = MetadataMerge.Apply(Keeper, [first], Choice(Title, "Max"), Now);

        Assert.Equal("Rex", keeperFixture.EffectiveTitle());
        Assert.Empty(outcome.ChosenFields);
        Assert.Equal([Notes], outcome.CopiedFields);
    }

    [Fact]
    public void From_RecordsTagsFieldsAndWhatTheyReplaced()
    {
        keeperFixture.Analyze(null, ["dog"]);
        Keeper.RejectTag(TagName.From("dog"), keeperFixture.Tick());
        Keeper.EditValue(Title, FieldValue.FromText("Rex"), Now);
        var before = Keeper.CaptureUserLayer();
        first.AddTag(TagName.From("dog"), Now);
        first.AddTag(TagName.From("beach"), Now);
        first.EditValue(Title, FieldValue.FromText("Max"), Now);
        first.EditValue(Notes, FieldValue.FromText("garden"), Now);
        var outcome = MetadataMerge.Apply(Keeper, [first], Choice(Title, "Max"), Now);

        var record = MetadataMergeRecord.From(before, Keeper, outcome, favoriteAdded: true);

        Assert.Equal(["dog", "beach"], record.AddedTags.Select(tag => tag.Value));
        Assert.Equal(["dog"], record.UnrejectedTags.Select(tag => tag.Value));
        Assert.True(record.FavoriteAdded);
        Assert.False(record.IsEmpty);
        var notes = Assert.Single(record.Fields, change => change.Field == Notes);
        Assert.Null(notes.Before);
        Assert.Equal(FieldValue.FromText("garden"), notes.After);
        var title = Assert.Single(record.Fields, change => change.Field == Title);
        Assert.Equal(FieldValue.FromText("Rex"), title.Before);
        Assert.Equal(FieldValue.FromText("Max"), title.After);
    }

    [Fact]
    public void From_NothingMerged_IsEmpty()
    {
        var before = Keeper.CaptureUserLayer();
        var outcome = MetadataMerge.Apply(Keeper, [first], Now);

        Assert.True(MetadataMergeRecord.From(before, Keeper, outcome, favoriteAdded: false).IsEmpty);
    }

    [Fact]
    public void Apply_Revert_PutsTheKeeperBack()
    {
        keeperFixture.Analyze(null, ["dog"]);
        Keeper.RejectTag(TagName.From("dog"), keeperFixture.Tick());
        Keeper.EditValue(Title, FieldValue.FromText("Rex"), Now);
        var record = Merge(Choice(Title, "Max"));

        var outcome = MetadataMergeRevert.Apply(Keeper, record, Now);

        Assert.Equal(["dog", "beach"], outcome.RemovedTags.Select(tag => tag.Value));
        Assert.Equal([Title, Notes], outcome.RevertedFields.Order());
        Assert.Empty(outcome.KeptFields);
        Assert.Empty(keeperFixture.EffectiveTags());
        Assert.Contains(Keeper.Rejections, rejection => rejection.Tag == TagName.From("dog"));
        Assert.Equal("Rex", keeperFixture.EffectiveTitle());
        Assert.Null(Keeper.GetUserValue(Notes));
    }

    [Fact]
    public void Apply_Revert_KeepsAFieldTheUserChangedAfterTheMerge()
    {
        var record = Merge(null);
        Keeper.EditValue(Notes, FieldValue.FromText("my own notes"), Now);

        var outcome = MetadataMergeRevert.Apply(Keeper, record, Now);

        Assert.Equal([Notes], outcome.KeptFields);
        Assert.Equal([Title], outcome.RevertedFields);
        Assert.Equal("my own notes", Keeper.GetUserValue(Notes)?.Value.Text);
    }

    [Fact]
    public void Apply_Revert_SkipsATagTheUserAlreadyRemoved()
    {
        var record = Merge(null);
        Keeper.RemoveTag(TagName.From("beach"));

        var outcome = MetadataMergeRevert.Apply(Keeper, record, Now);

        Assert.Equal(["dog"], outcome.RemovedTags.Select(tag => tag.Value));
    }

    [Fact]
    public void Apply_RevertTwice_ChangesNothingTheSecondTime()
    {
        var record = Merge(null);
        MetadataMergeRevert.Apply(Keeper, record, Now);

        var outcome = MetadataMergeRevert.Apply(Keeper, record, Now);

        Assert.False(outcome.Changed);
    }

    private static Dictionary<DescriptiveField, FieldValue> Choice(DescriptiveField field, string text) =>
        new() { [field] = FieldValue.FromText(text) };

    private MetadataMergeRecord Merge(IReadOnlyDictionary<DescriptiveField, FieldValue>? choices)
    {
        first.AddTag(TagName.From("dog"), Now);
        first.AddTag(TagName.From("beach"), Now);
        first.EditValue(Title, FieldValue.FromText("Max"), Now);
        first.EditValue(Notes, FieldValue.FromText("garden"), Now);
        var before = Keeper.CaptureUserLayer();
        var outcome = MetadataMerge.Apply(Keeper, [first], choices, Now);
        return MetadataMergeRecord.From(before, Keeper, outcome, favoriteAdded: false);
    }
}
