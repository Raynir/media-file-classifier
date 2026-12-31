using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Import;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Browsing.Selection;
using DomainCollection = MediaFileClassifier.Domain.Collections.Collection;

namespace MediaFileClassifier.Infrastructure.Tests.Browsing.LibraryItems;

/// <summary>
/// Reading result IDs by position stays inside the shown scope, like the counts and pages (MFC-1247).
/// </summary>
public sealed class LibraryItemsSourceTests : IAsyncLifetime
{
    private readonly List<MediaItem> items = [];
    private ImportTestBed bed = null!;
    private IndexedFolder other = null!;
    private Id<DomainCollection> collection;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        bed = await ImportTestBed.CreateAsync();
        var now = LibraryTestBed.Start;
        other = IndexedFolder.Create(bed.Library.Library.Id, bed.Root + "-other", bed.Root + "-other", now);
        await bed.Library.Folders.AddAsync(other, Token);

        // Every kind of item several times, so that the ones outside a scope lie between the ones inside it.
        for (var number = 0; number < 24; number++)
        {
            var item = MediaItem.Discover(
                number % 2 == 0 ? bed.Folder.Id : other.Id,
                RelativePath.From($"{(number % 3 == 0 ? "trip" : "home")}/IMG_{number:D2}.jpg"),
                MediaType.Image,
                1000 + number,
                now,
                now,
                (UInt128)number + 1,
                number % 4 < 2 ? now : now.AddDays(-30));
            item.SetFavorite(number % 5 == 0, now);
            if (number % 7 == 3)
            {
                item.ChangeStatus(MediaItemStatus.Excluded, now);
            }

            items.Add(item);
        }

        await bed.Library.Items.AddRangeAsync(items, Token);

        var album = DomainCollection.Create("Album", now);
        await bed.Library.Collections.AddAsync(album, Token);
        collection = album.Id;
        await bed.Library.Collections.AddMembershipsAsync([.. items.Where(IsMember).Select(item => new MembershipKey(collection, item.Id))], now, Token);
    }

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Theory]
    [InlineData("library")]
    [InlineData("folder")]
    [InlineData("subfolder")]
    [InlineData("collection")]
    [InlineData("favorites")]
    [InlineData("recent")]
    public async Task GetIdsAsync_GivesOnlyTheShownItems_NewestFirst(string name)
    {
        var (scope, shows) = Scope(name);
        var source = Source(scope);
        var expected = items.Where(item => item.Status != MediaItemStatus.Excluded && shows(item))
            .Select(item => item.Id)
            .OrderByDescending(id => id.ToString(), StringComparer.Ordinal)
            .ToList();

        var all = await source.GetIdsAsync(0, int.MaxValue, null, Token);
        var block = await source.GetIdsAsync(1, 2, null, Token);
        var newest = await ((IMediaResultSource)source).GetNewestIdAsync(Token);
        var selectedAll = await new ResolveItemSelectionQueryHandler(source)
            .Handle(new ResolveItemSelectionQuery(ItemSelection.All(expected[0], [], expected.Count)), Token);

        Assert.Equal(expected, all);
        Assert.Equal(expected.Skip(1).Take(2), block);
        Assert.Equal(expected[0], newest);
        Assert.Equal(expected, selectedAll);
        Assert.Equal((await source.GetPageAsync(0, 100, Token)).Select(item => item.Id), all);
        Assert.Equal(await source.CountAsync(Token), all.Count);
    }

    private static bool IsMember(MediaItem item) => item.SizeBytes % 3 == 1;

    private (BrowseScope Scope, Func<MediaItem, bool> Shows) Scope(string name) => name switch
    {
        "library" => (BrowseScope.All, _ => true),
        "folder" => (new FolderScope(other.Id), item => item.FolderId == other.Id),
        "subfolder" => (new FolderScope(bed.Folder.Id, "trip"), item => item.FolderId == bed.Folder.Id && item.Path.Value.StartsWith("trip/", StringComparison.Ordinal)),
        "collection" => (new CollectionScope(collection), IsMember),
        "favorites" => (BrowseScope.Favorites, item => item.IsFavorite),
        "recent" => (new RecentlyImportedScope(), item => item.ImportedAt == LibraryTestBed.Start),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private LibraryItemsSource Source(BrowseScope scope) =>
        new(bed.Sender, bed.Get<ILibrarySession>(), bed.LibraryBed.Clock) { Scope = scope };
}
