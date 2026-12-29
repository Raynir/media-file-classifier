using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;

namespace MediaFileClassifier.UseCases.Tests.LibraryPackages;

/// <summary>
/// Tests for <see cref="PackageFilterMapper"/>. In the JSON of a test, F1 and F2 are package folders (F1 is in the
/// library as T1, F2 isn't), C1 and C2 package collections (C1 is in the library as T2, C2 isn't) and S1 a folder and a
/// collection with the same ID on both sides.
/// </summary>
public sealed class PackageFilterMapperTests
{
    private const string Rating = """{"id":"rating","value":{"min":3,"max":null}}""";

    private static readonly Dictionary<string, Guid> Ids = new()
    {
        ["F1"] = Guid.Parse("f1000000-0000-7000-8000-000000000001"),
        ["F2"] = Guid.Parse("f2000000-0000-7000-8000-000000000002"),
        ["C1"] = Guid.Parse("c1000000-0000-7000-8000-000000000001"),
        ["C2"] = Guid.Parse("c2000000-0000-7000-8000-000000000002"),
        ["T1"] = Guid.Parse("a1000000-0000-7000-8000-000000000001"),
        ["T2"] = Guid.Parse("a2000000-0000-7000-8000-000000000002"),
        ["S1"] = Guid.Parse("b1000000-0000-7000-8000-000000000001"),
    };

    [Theory]
    [InlineData("""{"id":"folder","value":{"folders":["F1/2024"],"includeSubfolders":true}}""", """{"id":"folder","value":{"folders":["T1/Photos/2024"],"includeSubfolders":true}}""", 0)]
    [InlineData("""{"id":"folder","value":{"folders":["F1","F2"],"includeSubfolders":true}}""", """{"id":"folder","value":{"folders":["T1/Photos"],"includeSubfolders":true}}""", 1)]
    [InlineData("""{"id":"collection","value":{"values":["C1"]}}""", """{"id":"collection","value":{"values":["T2"]}}""", 0)]
    [InlineData("""{"id":"collection","value":{"values":["C1+","C2"]}}""", """{"id":"collection","value":{"values":["T2+"]}}""", 1)]
    [InlineData("""{"id":"collection","value":{"values":["C2"]}},""" + Rating, Rating, 1)]
    [InlineData("""{"id":"custom-field/number/C1","value":{"min":1,"max":null,"orNone":true}}""", """{"id":"custom-field/number/T2","value":{"min":1,"max":null,"orNone":true}}""", 0)]
    [InlineData("""{"id":"custom-field/choice/S1","value":{"values":["C1","C2","none"]}}""", """{"id":"custom-field/choice/S1","value":{"values":["T2","none"]}}""", 1)]
    [InlineData("""{"id":"custom-field/text/C2","value":{"text":"Anna"}},""" + Rating, Rating, 1)]
    [InlineData("""{"id":"custom-field/choice/S1","value":{"values":["C2"]}},""" + Rating, Rating, 1)]
    [InlineData(Rating + """,{"id":"folder","value":{"folders":["F1"],"includeSubfolders":true,"later":1}}""", Rating + """,{"id":"folder","value":{"folders":["T1/Photos"],"includeSubfolders":true,"later":1}}""", 0)]
    public void Map_IdsOfThePackage_BecomeTheLibrarysAndKeepTheRest(string filters, string expected, int dropped)
    {
        var result = Map(State(filters));

        // The app writes a plus sign escaped, like FilterStateSerializer.
        Assert.Equal(State(expected).Replace("+", "\\u002B", StringComparison.Ordinal), result.FiltersJson);
        Assert.Equal(dropped, result.Dropped);
    }

    [Fact]
    public void Map_NoFilterLeft_IsNull()
    {
        var result = Map(State("""{"id":"folder","value":{"folders":["F2"],"includeSubfolders":false}},{"id":"collection","value":{"values":["C2","C2+"]}}"""));

        Assert.Null(result.FiltersJson);
        Assert.Equal(3, result.Dropped);
    }

    [Theory]
    [InlineData("""{ "version": 1, "filters": [ {"id":"folder","value":{"folders":["S1/b","S1/a"],"includeSubfolders":true}} ] }""")]
    [InlineData("""{ "version": 1, "filters": [ {"id":"collection","value":{"values":["S1+"]}} ] }""")]
    [InlineData("""{ "version": 1, "filters": [ {"id":"someday","value":{"folders":["F1"]}} ] }""")]
    [InlineData("""{ "version": 1, "filters": [ {"id":"folder","value":{"folders":"F1"}}, {"id":"collection"}, 5, null ] }""")]
    [InlineData("""{ "version": 1, "filters": [ {"id":"collection","value":{"values":[]}} ] }""")]
    [InlineData("""{ "version": 1 }""")]
    [InlineData("""{ "filters": [], "filters": [] }""")]
    [InlineData("""{ "filters": [ {"id":"collection","value":{"values":["\ud83d"]}} ] }""")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("not JSON")]
    public void Map_NothingToChange_ReturnsTheSameString(string json)
    {
        var stored = Fill(json);

        var result = Map(stored);

        // A repeated import compares the strings, so even the spacing stays.
        Assert.Same(stored, result.FiltersJson);
        Assert.Equal(0, result.Dropped);
    }

    private static PackageFilterMapping Map(string json)
    {
        var folders = new PackageFolderMap(
        [
            new PackageFolderMapping(new PackageFolder(Ids["F1"], "Photos"), new Id<IndexedFolder>(Ids["T1"]), PackageFolderMappingSource.Items, string.Empty, "Photos"),
            new PackageFolderMapping(new PackageFolder(Ids["F2"], "Scans"), null, PackageFolderMappingSource.None),
            new PackageFolderMapping(new PackageFolder(Ids["S1"], "Same"), new Id<IndexedFolder>(Ids["S1"]), PackageFolderMappingSource.SameId),
        ]);
        return PackageFilterMapper.Map(json, folders, new Dictionary<Guid, Guid> { [Ids["C1"]] = Ids["T2"], [Ids["S1"]] = Ids["S1"] });
    }

    private static string State(string filters) => Fill("{\"version\":1,\"filters\":[" + filters + "]}");

    private static string Fill(string text) => Ids.Aggregate(text, (current, id) => current.Replace(id.Key, id.Value.ToString(), StringComparison.Ordinal));
}
