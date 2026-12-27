using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;

namespace MediaFileClassifier.Domain.Tests.Metadata.CustomFields;

public sealed class CustomValueMergeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    private readonly Id<CustomField> source = Id<CustomField>.New();
    private readonly Id<CustomField> place = Id<CustomField>.New();

    [Fact]
    public void Merge_FillsEmptyFields_AndKeepsTheKeepersValue()
    {
        var keeper = Item((source, "Phone"));
        var member = Item((source, "Camera"), (place, "Rome"));

        var outcome = MetadataMerge.Apply(keeper, [member], Now);

        Assert.True(outcome.Changed);
        Assert.Equal("Phone", keeper.GetCustomValue(source)!.Text);
        Assert.Equal("Rome", keeper.GetCustomValue(place)!.Text);
        Assert.Equal([source], outcome.CustomConflicts);
    }

    [Fact]
    public void Revert_TakesTheValueAway_UnlessItChangedSince()
    {
        var keeper = Item();
        var before = keeper.CaptureUserLayer();
        var outcome = MetadataMerge.Apply(keeper, [Item((source, "Camera"), (place, "Rome"))], Now);
        var record = MetadataMergeRecord.From(before, keeper, outcome, false);
        keeper.SetCustomValue(place, CustomFieldValue.FromText("Paris"), Now);

        var reverted = MetadataMergeRevert.Apply(keeper, record, Now);

        Assert.Equal([source], reverted.RemovedCustomFields);
        Assert.Null(keeper.GetCustomValue(source));
        Assert.Equal("Paris", keeper.GetCustomValue(place)!.Text);
    }

    private static ItemMetadata Item(params (Id<CustomField> Field, string Text)[] values)
    {
        var item = new ItemMetadata(Id<MediaItem>.New());
        foreach (var (field, text) in values)
        {
            item.SetCustomValue(field, CustomFieldValue.FromText(text), Now);
        }

        return item;
    }
}
