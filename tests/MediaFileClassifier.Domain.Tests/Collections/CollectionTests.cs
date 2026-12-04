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

    [Theory]
    [InlineData("Wedding", " wedding ", true)]
    [InlineData("Ёлка", "ёЛКА", true)]
    [InlineData("Wedding", "Weddings", false)]
    public void IsSameName_IgnoresCaseAndOuterSpaces(string left, string right, bool same) =>
        Assert.Equal(same, Collection.IsSameName(left, right));
}
