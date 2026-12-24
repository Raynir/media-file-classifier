using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Collections;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Media;
using MediaFileClassifier.Infrastructure.Tests.Search;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.UseCases;
using MediaFileClassifier.UseCases.Collections;
using MediaFileClassifier.UseCases.Collections.CreateCollection;
using MediaFileClassifier.UseCases.Collections.DeleteCollection;
using MediaFileClassifier.UseCases.Collections.GetCollectionCovers;
using MediaFileClassifier.UseCases.Collections.SetCollectionCover;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace MediaFileClassifier.Infrastructure.Tests.Collections;

/// <summary>
/// Tests for the collection cover use cases (E11-S03-T03, D705) against a real library and the real cover store: a custom
/// image is copied into the library and cleaned up when it is replaced, reset or its collection deleted.
/// </summary>
public sealed class CollectionCoverFlowTests : IAsyncLifetime
{
    private readonly List<CollectionsChanged> published = [];
    private readonly string folder = Path.Combine(Path.GetTempPath(), "mfc-cover-flow-" + Guid.NewGuid().ToString("N"));
    private LibraryTestBed bed = null!;
    private ServiceProvider services = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ISender Sender => services.GetRequiredService<ISender>();

    private string CoversDirectory => bed.Library.Layout.CoversDirectory;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(folder);
        bed = await LibraryTestBed.CreateAsync();
        services = new ServiceCollection()
            .AddSingleton<ILibrarySession>(new TestSession(bed.Library))
            .AddSingleton<TimeProvider>(bed.Clock)
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .AddSingleton(TestImages.Converter)
            .AddSingleton<ICollectionCoverStore, CollectionCoverStore>()
            .AddUseCases()
            .AddSingleton<INotificationHandler<CollectionsChanged>>(new Recorder(published))
            .BuildServiceProvider();
    }

    public async ValueTask DisposeAsync()
    {
        await services.DisposeAsync();
        await bed.DisposeAsync();
        TemporaryFolder.Delete(folder);
    }

    [Fact]
    public async Task SetImage_CopiesItIntoTheLibrary_ShowsItAsTheCover_AndPublishes()
    {
        var (collection, _) = await AddCollectionWithItemsAsync(2);
        var source = WritePicture("beach.png", 600, 400);

        var result = await Sender.Send(new SetCollectionCoverImageCommand(collection, source), Token);

        Assert.True(result.IsSet);
        var stored = Assert.Single(Directory.GetFiles(CoversDirectory));
        Assert.True(File.Exists(source));
        var covers = await Sender.Send(new GetCollectionCoversQuery(), Token);
        Assert.Equal(Path.GetFileName(stored), covers[collection].CustomFile);
        Assert.Equal(CollectionChange.Collections, Assert.Single(published).Change);
    }

    [Fact]
    public async Task SetImage_AgainOrAnItem_DeletesThePreviousCopy()
    {
        var (collection, items) = await AddCollectionWithItemsAsync(2);
        await Sender.Send(new SetCollectionCoverImageCommand(collection, WritePicture("a.png", 300, 300)), Token);
        await Sender.Send(new SetCollectionCoverImageCommand(collection, WritePicture("b.png", 300, 300)), Token);

        var second = Assert.Single(Directory.GetFiles(CoversDirectory));
        Assert.Equal(Path.GetFileName(second), (await Sender.Send(new GetCollectionCoversQuery(), Token))[collection].CustomFile);

        Assert.True(await Sender.Send(new SetCollectionCoverItemCommand(collection, items[1]), Token));

        Assert.Empty(Directory.GetFiles(CoversDirectory));
        var cover = (await Sender.Send(new GetCollectionCoversQuery(), Token))[collection];
        Assert.Equal((items[1], true), (cover.ItemId, cover.IsPinned));
    }

    [Fact]
    public async Task SetImage_NotAPicture_KeepsTheCoverAndPublishesNothing()
    {
        var (collection, items) = await AddCollectionWithItemsAsync(1);
        await Sender.Send(new SetCollectionCoverItemCommand(collection, items[0]), Token);
        published.Clear();
        var notes = Path.Combine(folder, "notes.png");
        await File.WriteAllTextAsync(notes, "hello", Token);

        var result = await Sender.Send(new SetCollectionCoverImageCommand(collection, notes), Token);

        Assert.Equal(new SetCollectionCoverImageResult(IsSet: false, CoverImageProblem.Unsupported), result);
        Assert.Empty(published);
        Assert.True((await Sender.Send(new GetCollectionCoversQuery(), Token))[collection].IsPinned);
        Assert.False(Directory.Exists(CoversDirectory) && Directory.GetFiles(CoversDirectory).Length > 0);
    }

    [Fact]
    public async Task SetImage_ForACollectionThatIsGone_StoresNothing()
    {
        var result = await Sender.Send(new SetCollectionCoverImageCommand(Id<Collection>.New(), WritePicture("a.png", 100, 100)), Token);

        Assert.Equal(new SetCollectionCoverImageResult(IsSet: false), result);
        Assert.Empty(Directory.GetFiles(CoversDirectory));
    }

    [Fact]
    public async Task Reset_DeletesTheCopy_AndTheFirstItemIsTheCoverAgain()
    {
        var (collection, items) = await AddCollectionWithItemsAsync(2);
        await Sender.Send(new SetCollectionCoverImageCommand(collection, WritePicture("a.png", 300, 300)), Token);

        Assert.True(await Sender.Send(new ResetCollectionCoverCommand(collection), Token));

        Assert.Empty(Directory.GetFiles(CoversDirectory));
        var cover = (await Sender.Send(new GetCollectionCoversQuery(), Token))[collection];
        Assert.Equal((items[0], false), (cover.ItemId, cover.IsPinned));
        Assert.False(await Sender.Send(new ResetCollectionCoverCommand(Id<Collection>.New()), Token));
    }

    [Fact]
    public async Task DeleteCollection_DeletesItsCopy_AndKeepsTheOthers()
    {
        var (wedding, _) = await AddCollectionWithItemsAsync(1);
        var trip = Collection.Create("Trip", bed.Clock.GetUtcNow());
        await bed.Library.Collections.AddAsync(trip, Token);
        await Sender.Send(new SetCollectionCoverImageCommand(wedding, WritePicture("a.png", 300, 300)), Token);
        await Sender.Send(new SetCollectionCoverImageCommand(trip.Id, WritePicture("b.png", 300, 300)), Token);
        Assert.Equal(2, Directory.GetFiles(CoversDirectory).Length);

        Assert.True(await Sender.Send(new DeleteCollectionCommand(wedding), Token));

        var left = Assert.Single(Directory.GetFiles(CoversDirectory));
        Assert.Equal(Path.GetFileName(left), (await Sender.Send(new GetCollectionCoversQuery(), Token))[trip.Id].CustomFile);
    }

    [Fact]
    public async Task GetCovers_NoOpenLibrary_IsEmpty()
    {
        await using var closed = new ServiceCollection()
            .AddSingleton<ILibrarySession>(new TestSession(null))
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .AddUseCases()
            .BuildServiceProvider();

        Assert.Empty(await closed.GetRequiredService<ISender>().Send(new GetCollectionCoversQuery(), Token));
    }

    private async Task<(Id<Collection> Collection, List<Id<MediaItem>> Items)> AddCollectionWithItemsAsync(int count)
    {
        var created = await Sender.Send(new CreateCollectionCommand("Wedding", null), Token);
        var collection = created.CollectionId!.Value;
        List<Id<MediaItem>> items = [];
        for (var number = 1; number <= count; number++)
        {
            var item = bed.NewItem(number);
            await bed.Library.Items.AddAsync(item, Token);
            items.Add(item.Id);
            await bed.Library.Collections.AddMembershipsAsync([new MembershipKey(collection, item.Id)], bed.Clock.Tick(), Token);
        }

        published.Clear();
        return (collection, items);
    }

    private string WritePicture(string name, int width, int height)
    {
        var path = Path.Combine(folder, name);
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Orange);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private sealed class Recorder(List<CollectionsChanged> published) : INotificationHandler<CollectionsChanged>
    {
        public Task Handle(CollectionsChanged notification, CancellationToken cancellationToken)
        {
            published.Add(notification);
            return Task.CompletedTask;
        }
    }
}
