using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// Tests for the saved searches of a library (E09-S09-T01): every kind of search is stored and read back exactly, names are
/// unique ignoring case, and rows from before schema 30 come back as text searches.
/// </summary>
public sealed class SavedSearchRepositoryTests : IAsyncLifetime
{
    private LibraryTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ISavedSearchRepository Searches => bed.Library.SavedSearches;

    public async ValueTask InitializeAsync() => bed = await LibraryTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    public static TheoryData<string> Kinds => ["text", "filters", "field", "image", "similar"];

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task AddAndGet_EachKind_ReadsBackExactly(string kind)
    {
        var query = Query(kind);
        var search = SavedSearch.Create("Search", query, bed.Clock.GetUtcNow());

        Assert.True(await Searches.AddAsync(search, Token));
        await bed.ReopenAsync();
        var stored = await bed.Library.SavedSearches.GetAsync(search.Id, Token);

        Assert.Equal(query, stored?.Query);
        Assert.Equal((search.Name, search.CreatedAt, search.CreatedAt), (stored?.Name, stored?.CreatedAt, stored?.UpdatedAt));
        Assert.Equal([search.Id], (await bed.Library.SavedSearches.GetAllAsync(Token)).Select(saved => saved.Id));
    }

    [Fact]
    public async Task GetListings_EveryKind_GivesWhatTheListNeedsAndWhetherTheImageIsThere()
    {
        var text = SavedSearch.Create("Text", Query("text"), bed.Clock.GetUtcNow());
        var image = SavedSearch.Create("Image", Query("image"), bed.Clock.GetUtcNow());
        var similar = SavedSearch.Create("Similar", Query("similar"), bed.Clock.GetUtcNow());
        foreach (var search in new[] { text, image, similar })
        {
            await Searches.AddAsync(search, Token);
        }

        await bed.ReopenAsync();
        var listings = (await bed.Library.SavedSearches.GetListingsAsync(Token)).ToDictionary(listing => listing.Name);

        Assert.Equal((SavedSearchKind.Text, false), (listings["Text"].Kind, listings["Text"].HasImage));
        Assert.Equal((SavedSearchKind.Image, "sea.jpg", true), (listings["Image"].Kind, listings["Image"].ImageName, listings["Image"].HasImage));
        Assert.Equal("IMG_1.jpg", listings["Similar"].SimilarName);
        Assert.Equal(Query("similar").SimilarItemIds, listings["Similar"].SimilarItemIds);
        Assert.Equal(image.Id, listings["Image"].Id);
    }

    [Fact]
    public async Task GetListings_AnEmptyPictureBlob_IsNotAnImage()
    {
        var image = SavedSearch.Create("Image", Query("image"), bed.Clock.GetUtcNow());
        await Searches.AddAsync(image, Token);
        await using (var db = await new LibraryConnectionFactory(bed.Temporary.DatabasePath).CreateContextAsync(cancellationToken: Token))
        {
            await db.Database.ExecuteSqlAsync($"""UPDATE "saved_search" SET "image_copy" = zeroblob(0)""", Token);
        }

        var listing = Assert.Single(await Searches.GetListingsAsync(Token));

        Assert.Equal((SavedSearchKind.Image, false), (listing.Kind, listing.HasImage));
    }

    [Fact]
    public async Task Add_NameOfAnotherIgnoringCaseAndSpaces_IsRefused()
    {
        await Searches.AddAsync(SavedSearch.Create("Red cars", Query("text"), bed.Clock.GetUtcNow()), Token);

        Assert.False(await Searches.AddAsync(SavedSearch.Create("  RED CARS ", Query("filters"), bed.Clock.GetUtcNow()), Token));
        Assert.Single(await Searches.GetAllAsync(Token));
    }

    [Fact]
    public async Task Rename_ChecksTheOtherNames_ButAllowsACaseChangeOfItsOwn()
    {
        var cars = SavedSearch.Create("Red cars", Query("text"), bed.Clock.GetUtcNow());
        var beach = SavedSearch.Create("Beach", Query("filters"), bed.Clock.GetUtcNow());
        await Searches.AddAsync(cars, Token);
        await Searches.AddAsync(beach, Token);
        var renamedAt = bed.Clock.Tick();

        Assert.Equal(SavedSearchWriteOutcome.NameTaken, await Searches.RenameAsync(beach.Id, "red CARS", renamedAt, Token));
        Assert.Equal(SavedSearchWriteOutcome.Done, await Searches.RenameAsync(cars.Id, " RED CARS ", renamedAt, Token));
        Assert.Equal(SavedSearchWriteOutcome.NotFound, await Searches.RenameAsync(Id<SavedSearch>.New(), "Other", renamedAt, Token));
        var stored = await Searches.GetAsync(cars.Id, Token);
        Assert.Equal(("RED CARS", renamedAt), (stored?.Name, stored?.UpdatedAt));
        Assert.Equal("Beach", (await Searches.GetAsync(beach.Id, Token))?.Name);
    }

    [Fact]
    public async Task Update_ReplacesTheSearch_KeepingTheNameAndCreationTime()
    {
        var search = SavedSearch.Create("Search", Query("text"), bed.Clock.GetUtcNow());
        await Searches.AddAsync(search, Token);
        var updatedAt = bed.Clock.Tick();

        Assert.True(await Searches.UpdateAsync(search.Id, Query("image"), updatedAt, Token));
        Assert.False(await Searches.UpdateAsync(Id<SavedSearch>.New(), Query("image"), updatedAt, Token));
        var stored = await Searches.GetAsync(search.Id, Token);
        Assert.Equal(Query("image"), stored?.Query);
        Assert.Equal(("Search", search.CreatedAt, updatedAt), (stored?.Name, stored?.CreatedAt, stored?.UpdatedAt));
    }

    [Fact]
    public async Task Delete_RemovesOnlyThatSearch()
    {
        var keep = SavedSearch.Create("Keep", Query("text"), bed.Clock.GetUtcNow());
        var gone = SavedSearch.Create("Gone", Query("similar"), bed.Clock.GetUtcNow());
        await Searches.AddAsync(keep, Token);
        await Searches.AddAsync(gone, Token);

        Assert.True(await Searches.DeleteAsync(gone.Id, Token));
        Assert.False(await Searches.DeleteAsync(gone.Id, Token));
        Assert.Equal([keep.Id], (await Searches.GetAllAsync(Token)).Select(search => search.Id));
    }

    [Fact]
    public async Task Writes_RaiseChanged_OnlyWhenSomethingChanged()
    {
        var changes = 0;
        Searches.Changed += (_, _) => changes++;
        var search = SavedSearch.Create("Search", Query("text"), bed.Clock.GetUtcNow());

        await Searches.AddAsync(search, Token);
        await Searches.AddAsync(SavedSearch.Create("search", Query("text"), bed.Clock.GetUtcNow()), Token);
        await Searches.RenameAsync(search.Id, "Renamed", bed.Clock.Tick(), Token);
        await Searches.UpdateAsync(search.Id, Query("filters"), bed.Clock.Tick(), Token);
        await Searches.DeleteAsync(search.Id, Token);
        await Searches.DeleteAsync(search.Id, Token);

        Assert.Equal(4, changes);
    }

    [Fact]
    public async Task Upgrade_To30_RowsFromBeforeAreTextSearches()
    {
        var created = bed.Clock.GetUtcNow();
        await bed.Library.DisposeAsync();
        await using (var db = await new LibraryConnectionFactory(bed.Temporary.DatabasePath).CreateContextAsync(cancellationToken: Token))
        {
            var migrations = db.Database.GetMigrations().ToList();
            await db.GetService<IMigrator>().MigrateAsync(migrations[migrations.FindIndex(name => name.EndsWith("_SavedSearchDefinitions", StringComparison.Ordinal)) - 1], cancellationToken: Token);
            await db.Database.ExecuteSqlAsync(
                $"""INSERT INTO "saved_search" ("id", "name", "query_text", "filters_json", "sort", "created_at") VALUES ({Guid.NewGuid().ToString()}, 'Old', 'beach', NULL, {(int)SortMode.Date}, {created.ToUnixTimeMilliseconds()})""",
                Token);
        }

        bed.ReleaseConnections();
        await bed.OpenAgainAsync();

        Assert.Equal(Library.CurrentSchemaVersion, bed.Library.Library.SchemaVersion);
        var stored = Assert.Single(await bed.Library.SavedSearches.GetAllAsync(Token));
        Assert.Equal(SavedSearchQuery.ForText("beach", null, SortMode.Date, descending: true), stored.Query);
        Assert.Equal(("Old", created, created), (stored.Name, stored.CreatedAt, stored.UpdatedAt));
    }

    private static SavedSearchQuery Query(string kind) => kind switch
    {
        "text" => SavedSearchQuery.ForText("beach type:video -dog", """{"version":1,"filters":[]}""", SortMode.Name, descending: false),
        "filters" => SavedSearchQuery.ForText(null, """{"version":1,"filters":[{"id":"media-type","value":{"values":["Video"]}}]}""", SortMode.Size, descending: true),
        "field" => SavedSearchQuery.ForText("beach", null, SortMode.CustomField, descending: false).WithSortField(new Id<Domain.Metadata.CustomFields.CustomField>(Guid.Parse("0193a7c4-0000-7000-8000-000000000002"))),
        "image" => SavedSearchQuery.ForImage(
            "sea.jpg",
            new[] { 0.1f, -0.2f, 0.30000001f, float.Epsilon },
            new Id<Domain.Analysis.ModelRegistration>(Guid.Parse("0193a7c4-0000-7000-8000-000000000001")),
            new byte[] { 1, 2, 3, 255 },
            null,
            SortMode.Relevance,
            descending: true),
        _ => SavedSearchQuery.ForSimilar(
            [new Id<MediaItem>(Guid.Parse("0193a7c4-0000-7000-8000-000000000002")), new Id<MediaItem>(Guid.Parse("0193a7c4-0000-7000-8000-000000000003"))],
            "IMG_1.jpg",
            null,
            SortMode.Date,
            descending: false),
    };
}
