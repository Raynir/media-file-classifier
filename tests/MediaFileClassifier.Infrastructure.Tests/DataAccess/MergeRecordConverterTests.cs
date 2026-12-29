using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// Tests for <see cref="MergeRecordConverter"/>: the collections a merge added (E11-S02-T06) round-trip, and entries
/// written before they were stored still read.
/// </summary>
public sealed class MergeRecordConverterTests
{
    [Fact]
    public void RoundTrip_KeepsTheAddedCollectionsInOrder()
    {
        Id<Collection>[] collections = [Id<Collection>.New(), Id<Collection>.New()];
        var record = new MetadataMergeRecord([TagName.From("beach")], [], [], FavoriteAdded: false) { AddedCollections = collections };

        var read = MergeRecordConverter.FromJson(MergeRecordConverter.ToJson(record));

        Assert.Equal(collections, read?.AddedCollections);
        Assert.False(read?.IsEmpty);
    }

    [Fact]
    public void RoundTrip_KeepsTheCustomFieldValuesOfEveryType()
    {
        CustomFieldEntry[] values =
        [
            new(Id<CustomField>.New(), CustomFieldValue.FromText("a: \"b\"\nc"), DateTimeOffset.UnixEpoch),
            new(Id<CustomField>.New(), CustomFieldValue.FromNumber(-0.000123456789), DateTimeOffset.UnixEpoch.AddDays(1)),
            new(Id<CustomField>.New(), CustomFieldValue.FromDate(new DateOnly(2026, 12, 24)), DateTimeOffset.UnixEpoch),
            new(Id<CustomField>.New(), CustomFieldValue.FromChoice(Id<CustomFieldChoice>.New()), DateTimeOffset.UnixEpoch),
            new(Id<CustomField>.New(), CustomFieldValue.FromRating(5), DateTimeOffset.UnixEpoch),
        ];
        var record = new MetadataMergeRecord([], [], [], FavoriteAdded: false) { CustomValues = values };

        var read = MergeRecordConverter.FromJson(MergeRecordConverter.ToJson(record));

        Assert.Equal(values, read?.CustomValues);
        Assert.Empty(MergeRecordConverter.FromJson("""{"addedTags":[],"unrejectedTags":[],"fields":[],"favoriteAdded":true}""")!.CustomValues);
    }

    [Fact]
    public void FromJson_EntryWrittenBeforeCollections_HasNoAddedCollections()
    {
        var read = MergeRecordConverter.FromJson("""{"addedTags":["beach"],"unrejectedTags":[],"fields":[],"favoriteAdded":true}""");

        Assert.Empty(read!.AddedCollections);
        Assert.True(read.FavoriteAdded);
    }

    [Fact]
    public void IsEmpty_OnlyCollectionsAdded_IsFalse() =>
        Assert.False(new MetadataMergeRecord([], [], [], FavoriteAdded: false) { AddedCollections = [Id<Collection>.New()] }.IsEmpty);
}
