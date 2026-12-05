using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;

namespace MediaFileClassifier.Domain.Tests.Collections;

/// <summary>
/// Tests for <see cref="Collection"/>.
/// </summary>
public sealed class CollectionTests
{
    [Fact]
    public void Create_IsFlat()
    {
        var collection = Collection.Create(" Holidays ", DateTimeOffset.UnixEpoch);

        Assert.Null(collection.ParentId);
        Assert.Null(collection.CoverItemId);
        Assert.Equal("Holidays", collection.Name);
    }

    [Fact]
    public void Collection_CannotBeItsOwnParent()
    {
        var id = Id<Collection>.New();

        Assert.Throws<ArgumentException>(() => new Collection(id, "Loop", id, DateTimeOffset.UnixEpoch));
    }

    [Theory]
    [InlineData(null, CollectionNameError.Blank)]
    [InlineData("", CollectionNameError.Blank)]
    [InlineData(" \t ", CollectionNameError.Blank)]
    [InlineData("Wedding", null)]
    public void CheckName_ReportsBlankNames(string? name, CollectionNameError? error) =>
        Assert.Equal(error, Collection.CheckName(name));

    [Fact]
    public void CheckName_CountsTheTrimmedLength()
    {
        Assert.Null(Collection.CheckName($"  {new string('a', Collection.MaxNameLength)}  "));
        Assert.Equal(CollectionNameError.TooLong, Collection.CheckName(new string('a', Collection.MaxNameLength + 1)));
    }

    [Fact]
    public void MoveTo_OtherParentOrTopLevel_ChangesTheParent_ButNeverToItself()
    {
        var parent = Id<Collection>.New();
        var collection = Collection.Create("Italy", null, DateTimeOffset.UnixEpoch);
        Assert.True(collection.IncludeSubCollections);

        collection.MoveTo(parent);
        Assert.Equal(parent, collection.ParentId);
        collection.MoveTo(null);
        Assert.Null(collection.ParentId);
        Assert.Throws<ArgumentException>(() => collection.MoveTo(collection.Id));
        Assert.Null(collection.ParentId);
    }

    [Theory]
    [InlineData("Italy", new string[0], "Italy")]
    [InlineData(" Italy ", new[] { "Rome" }, "Italy")]
    [InlineData("Italy", new[] { "ITALY" }, "Italy (2)")]
    [InlineData("Italy", new[] { "italy", "Italy (2)" }, "Italy (3)")]
    [InlineData("Italy (2)", new[] { "Italy (2)" }, "Italy (2) (2)")]
    public void FindFreeName_NumbersATakenName(string name, string[] taken, string expected) =>
        Assert.Equal(expected, Collection.FindFreeName(name, candidate => taken.Any(other => Collection.IsSameName(other, candidate))));

    [Fact]
    public void FindFreeName_LongName_IsShortenedToFitTheNumber()
    {
        // The cut for " (2)" falls inside the emoji, so the whole emoji goes.
        var name = new string('a', Collection.MaxNameLength - 5) + "😀bbb";

        var free = Collection.FindFreeName(name, candidate => candidate == name);

        Assert.Equal(new string('a', Collection.MaxNameLength - 5) + " (2)", free);
        Assert.Null(Collection.CheckName(free));
    }

    [Theory]
    [InlineData("Wedding", " wedding ", true)]
    [InlineData("Ёлка", "ёЛКА", true)]
    [InlineData("Wedding", "Weddings", false)]
    public void IsSameName_IgnoresCaseAndOuterSpaces(string left, string right, bool same) =>
        Assert.Equal(same, Collection.IsSameName(left, right));
}
