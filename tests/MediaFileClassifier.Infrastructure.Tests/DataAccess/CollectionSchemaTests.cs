using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// Library schema 26 adds the manual order of collection memberships and the collection cover (E11-S02-T01); schema 27
/// adds whether a collection includes its sub-collections (E11-S04-T01); schema 28 adds the custom cover file (E11-S03-T03).
/// </summary>
public sealed class CollectionSchemaTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Upgrade_ExistingMemberships_AreOrderedAsTheyWereAdded()
    {
        await using var bed = await LibraryTestBed.CreateAsync();
        var collection = Collection.Create("Wedding", bed.Clock.GetUtcNow());
        await bed.Library.Collections.AddAsync(collection, Token);
        var items = new[] { bed.NewItem(1), bed.NewItem(2), bed.NewItem(3) };
        foreach (var item in items)
        {
            await bed.Library.Items.AddAsync(item, Token);
        }

        // Added newest item first, so the order to keep isn't the insertion order of the rows.
        await bed.Library.Collections.AddMembershipsAsync([new MembershipKey(collection.Id, items[2].Id)], bed.Clock.Tick(), Token);
        await bed.Library.Collections.AddMembershipsAsync([new MembershipKey(collection.Id, items[0].Id)], bed.Clock.Tick(), Token);
        await bed.Library.Collections.AddMembershipsAsync([new MembershipKey(collection.Id, items[1].Id)], bed.Clock.Tick(), Token);
        await bed.Library.DisposeAsync();
        await using (var db = await new LibraryConnectionFactory(bed.Temporary.DatabasePath).CreateContextAsync(cancellationToken: Token))
        {
            var migrations = db.Database.GetMigrations().ToList();
            await db.GetService<IMigrator>().MigrateAsync(migrations[migrations.FindIndex(name => name.EndsWith("_CollectionOrderAndCover", StringComparison.Ordinal)) - 1], cancellationToken: Token);
        }

        SqliteConnection.ClearAllPools();
        await bed.OpenAgainAsync();

        Assert.Equal(Library.CurrentSchemaVersion, bed.Library.Library.SchemaVersion);
        var memberships = await bed.Library.Collections.GetMembershipsAsync([.. items.Select(item => item.Id)], Token);
        Assert.Equal(
            [(items[2].Id, 0L), (items[0].Id, 1L), (items[1].Id, 2L)],
            memberships.OrderBy(membership => membership.Position).Select(membership => (membership.ItemId, membership.Position)));
        var stored = await bed.Library.Collections.GetAsync(collection.Id, Token);
        Assert.Equal("Wedding", stored?.Name);
        Assert.Null(stored?.CoverItemId);
    }

    [Fact]
    public async Task Upgrade_To27_ExistingCollectionsIncludeTheirSubCollections()
    {
        await using var bed = await LibraryTestBed.CreateAsync();
        var trips = Collection.Create("Trips", bed.Clock.GetUtcNow());
        var italy = Collection.Create("Italy", trips.Id, bed.Clock.GetUtcNow());
        await bed.Library.Collections.AddAsync(trips, Token);
        await bed.Library.Collections.AddAsync(italy, Token);
        await bed.Library.Collections.SetIncludeSubCollectionsAsync(trips.Id, false, Token);
        await bed.Library.DisposeAsync();
        await using (var db = await new LibraryConnectionFactory(bed.Temporary.DatabasePath).CreateContextAsync(cancellationToken: Token))
        {
            await db.GetService<IMigrator>().MigrateAsync(
                db.Database.GetMigrations().Single(name => name.EndsWith("_CollectionOrderAndCover", StringComparison.Ordinal)),
                cancellationToken: Token);
        }

        SqliteConnection.ClearAllPools();
        await bed.OpenAgainAsync();

        Assert.Equal(Library.CurrentSchemaVersion, bed.Library.Library.SchemaVersion);
        var stored = await bed.Library.Collections.GetAsync(trips.Id, Token);
        Assert.True(stored?.IncludeSubCollections);
        Assert.Equal(trips.Id, (await bed.Library.Collections.GetAsync(italy.Id, Token))?.ParentId);
    }

    [Fact]
    public async Task Upgrade_To28_ExistingCollectionsHaveNoCoverFile_AndKeepTheirPinnedItem()
    {
        await using var bed = await LibraryTestBed.CreateAsync();
        var item = bed.NewItem(1);
        await bed.Library.Items.AddAsync(item, Token);
        var wedding = Collection.Create("Wedding", bed.Clock.GetUtcNow());
        await bed.Library.Collections.AddAsync(wedding, Token);
        await bed.Library.Collections.AddMembershipsAsync([new MembershipKey(wedding.Id, item.Id)], bed.Clock.Tick(), Token);
        await bed.Library.Collections.SetCoverItemAsync(wedding.Id, item.Id, Token);
        await bed.Library.DisposeAsync();
        await using (var db = await new LibraryConnectionFactory(bed.Temporary.DatabasePath).CreateContextAsync(cancellationToken: Token))
        {
            await db.GetService<IMigrator>().MigrateAsync(
                db.Database.GetMigrations().Single(name => name.EndsWith("_CollectionIncludeSubCollections", StringComparison.Ordinal)),
                cancellationToken: Token);
        }

        SqliteConnection.ClearAllPools();
        await bed.OpenAgainAsync();

        Assert.Equal(Library.CurrentSchemaVersion, bed.Library.Library.SchemaVersion);
        var stored = await bed.Library.Collections.GetAsync(wedding.Id, Token);
        Assert.Null(stored?.CoverFile);
        Assert.Equal(item.Id, stored?.CoverItemId);
    }
}
