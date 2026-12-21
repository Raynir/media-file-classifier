using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Embeddings;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.AI;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;
using MediaFileClassifier.Testing.AI;
using MediaFileClassifier.Testing.Media;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.UseCases.Embeddings;
using MediaFileClassifier.UseCases.SavedSearches;
using MediaFileClassifier.UseCases.SavedSearches.CountSavedSearch;
using MediaFileClassifier.UseCases.SavedSearches.DeleteSavedSearch;
using MediaFileClassifier.UseCases.SavedSearches.GetSavedSearches;
using MediaFileClassifier.UseCases.SavedSearches.OpenSavedSearch;
using MediaFileClassifier.UseCases.SavedSearches.RenameSavedSearch;
using MediaFileClassifier.UseCases.SavedSearches.SaveSearch;
using MediaFileClassifier.UseCases.SavedSearches.UpdateSavedSearch;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.LoadReferenceImage;
using MediaFileClassifier.UseCases.Search.SearchMedia;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace MediaFileClassifier.Infrastructure.Tests.Search;

/// <summary>
/// Saving a search and opening it again (E09-S09-T01) against a real library and search index: every kind of search comes
/// back as the same search, an image search keeps its embedding and a small copy, and a "find similar" search drops the
/// items forgotten since.
/// </summary>
public sealed class SavedSearchTests : IAsyncLifetime
{
    private const int Dimension = 8;
    private const string ReferenceKey = "reference picture";

    private SearchTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await SearchTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task SaveAndOpen_TextWithOperatorsFiltersAndOrder_IsTheSameSearch()
    {
        using var app = Create(ImageProvider());
        var search = new SearchDefinition("beach type:video -dog \"red car\"", SearchTestBed.FavoritesOnly, new SortChoice(SortMode.Name, Descending: false));

        var saved = await app.SaveAsync("Beach videos", search);
        var opened = await app.OpenAsync(saved.Id!.Value);

        Assert.Equal(SaveSearchOutcome.Saved, saved.Outcome);
        Assert.Equal("Beach videos", opened?.Name);
        Assert.True(search.IsSameSearch(opened?.Search));
    }

    [Fact]
    public async Task SaveAndOpen_FiltersAlone_IsTheSameSearch()
    {
        using var app = Create(ImageProvider());
        var search = new SearchDefinition(string.Empty, SearchTestBed.FavoritesOnly, new SortChoice(SortMode.Size, Descending: true));

        var saved = await app.SaveAsync("Favorites by size", search);

        Assert.True(search.IsSameSearch((await app.OpenAsync(saved.Id!.Value))?.Search));
    }

    [Fact]
    public async Task SaveAndOpen_ImageSearch_StoresTheEmbeddingAndASmallCopy_AndFindsTheSameItems()
    {
        var provider = ImageProvider();
        var model = await RegisterAsync(provider);
        var close = await AddAsync(model, 1, 0.9f);
        var far = await AddAsync(model, 2, 0.1f);
        using var app = Create(provider);
        var picture = new ReferenceImage(new AiImage(await File.ReadAllBytesAsync(SampleMedia.JpegWithExif, Token), "image/jpeg", "sea.jpg"), "sea.jpg");
        var search = new SearchDefinition(string.Empty, FilterState.Empty, SortChoice.SearchDefault, Image: picture);

        var saved = await app.SaveAsync("Like sea.jpg", search);
        var stored = (await bed.Library.Library.SavedSearches.GetAsync(saved.Id!.Value, Token))!.Query;
        var opened = (await app.OpenAsync(saved.Id.Value))?.Search;

        Assert.Equal(SavedSearchKind.Image, stored.Kind);
        Assert.Equal(model.Id, stored.ImageModelId);
        Assert.Equal(FakeEmbeddingProvider.VectorFor(ReferenceKey, Dimension), stored.ImageEmbedding!.Value.ToArray());
        using (var copy = SKBitmap.Decode(stored.ImageCopy!.Value.ToArray()))
        {
            Assert.Equal(256, Math.Max(copy.Width, copy.Height));
        }

        Assert.Equal("sea.jpg", opened?.Image?.Name);
        Assert.Equal(stored.ImageEmbedding.Value.ToArray(), opened?.Image?.StoredVector?.Vector.ToArray());
        var original = await app.SearchAsync(new SearchMediaQuery { ReferenceImage = picture });
        var again = await app.SearchAsync(new SearchMediaQuery { ReferenceImage = opened!.Image });
        Assert.Equal([close.Id, far.Id], original.Hits.Select(hit => hit.ItemId));
        Assert.Equal(original.Hits.Select(hit => (hit.ItemId, hit.Similarity)), again.Hits.Select(hit => (hit.ItemId, hit.Similarity)));
    }

    [Fact]
    public async Task Open_ImageSearch_AfterTheSearchModelChanged_EncodesTheStoredCopy()
    {
        var picture = new ReferenceImage(new AiImage(await File.ReadAllBytesAsync(SampleMedia.JpegWithExif, Token), "image/jpeg", "sea.jpg"), "sea.jpg");
        Id<SavedSearch> id;
        using (var before = Create(ImageProvider()))
        {
            id = (await before.SaveAsync("Like sea.jpg", new SearchDefinition(string.Empty, FilterState.Empty, SortChoice.SearchDefault, Image: picture))).Id!.Value;
        }

        var newer = new FakeEmbeddingProvider(dimension: Dimension, modelName: "newer-embedder", imageKey: image => image.MediaType);
        var newModel = await RegisterAsync(newer);
        var item = await AddAsync(newModel, 1, 0.8f, key: SavedSearchConverter.CopyMediaType);
        using var after = Create(newer);

        var opened = (await after.OpenAsync(id))?.Search;
        var results = await after.SearchAsync(new SearchMediaQuery { ReferenceImage = opened!.Image });

        Assert.Equal([item.Id], results.Hits.Select(hit => hit.ItemId));
        Assert.Equal(SemanticSearchStatus.Used, results.Semantic);
    }

    [Fact]
    public async Task SaveAndOpen_FindSimilar_KeepsTheItems_AndDropsThoseForgotten()
    {
        var first = await bed.AddItemAsync(1);
        var second = await bed.AddItemAsync(2);
        using var app = Create(ImageProvider());
        var similar = new SimilarSource(first.Id, first.Path.FileName) { ItemIds = [first.Id, second.Id] };
        var search = new SearchDefinition(string.Empty, SearchTestBed.FavoritesOnly, SortChoice.SearchDefault, Similar: similar);

        var id = (await app.SaveAsync("Similar", search)).Id!.Value;
        var opened = (await app.OpenAsync(id))?.Search;
        await bed.Library.Library.Items.DeleteAsync(first.Id, Token);
        var afterForget = (await app.OpenAsync(id))?.Search;
        await bed.Library.Library.Items.DeleteAsync(second.Id, Token);
        var allGone = await app.OpenAsync(id);

        Assert.Equal([first.Id, second.Id], opened?.Similar?.ItemIds);
        Assert.Equal(first.FileModifiedAt, opened?.Similar?.FileModifiedAt);
        Assert.Equal(SearchTestBed.FavoritesOnly, opened?.Filters);
        Assert.Equal([second.Id], afterForget?.Similar?.ItemIds);
        Assert.Equal(second.Id, afterForget?.Similar?.ItemId);
        Assert.Equal("Similar", allGone?.Name);
        Assert.Null(allGone?.Search);
    }

    [Fact]
    public async Task Save_RefusesABadName_ATakenName_AndNothingToSave()
    {
        using var app = Create(ImageProvider());
        var text = new SearchDefinition("beach", FilterState.Empty, SortChoice.SearchDefault);
        await app.SaveAsync("Beach", text);

        Assert.Equal(SaveSearchOutcome.NameTaken, (await app.SaveAsync("  bEACH ", text)).Outcome);
        Assert.Equal(SaveSearchOutcome.InvalidName, (await app.SaveAsync("   ", text)).Outcome);
        Assert.Equal(SaveSearchOutcome.InvalidName, (await app.SaveAsync(new string('a', SavedSearch.MaxNameLength + 1), text)).Outcome);
        Assert.Equal(SaveSearchOutcome.NothingToSave, (await app.SaveAsync("Empty", text with { Text = " " })).Outcome);
        Assert.Equal(SaveSearchOutcome.Saved, (await app.SaveAsync($"  {new string('a', SavedSearch.MaxNameLength)}  ", text)).Outcome);
    }

    [Fact]
    public async Task Save_ImageSearch_WithoutAnImageModel_IsRefused()
    {
        using var app = Create(provider: null);
        var picture = new ReferenceImage(new AiImage(await File.ReadAllBytesAsync(SampleMedia.JpegWithExif, Token), "image/jpeg", "sea.jpg"), "sea.jpg");

        var saved = await app.SaveAsync("Like sea.jpg", new SearchDefinition(string.Empty, FilterState.Empty, SortChoice.SearchDefault, Image: picture));

        Assert.Equal(SaveSearchOutcome.ImageUnavailable, saved.Outcome);
        Assert.Empty(await bed.Library.Library.SavedSearches.GetAllAsync(Token));
    }

    [Fact]
    public async Task Update_ReplacesTheSearch_KeepsTheName_AndUndoPutsTheOldOneBack()
    {
        using var app = Create(ImageProvider());
        var before = new SearchDefinition("beach", FilterState.Empty, SortChoice.SearchDefault);
        var after = new SearchDefinition("beach -dog", SearchTestBed.FavoritesOnly, new SortChoice(SortMode.Name, Descending: false));
        var id = (await app.SaveAsync("Beach", before)).Id!.Value;

        var updated = await app.UpdateAsync(id, after);
        var opened = await app.OpenAsync(id);
        var undone = await app.UpdateAsync(id, before);

        Assert.Equal(SaveSearchOutcome.Saved, updated);
        Assert.Equal("Beach", opened?.Name);
        Assert.True(after.IsSameSearch(opened?.Search));
        Assert.Equal(SaveSearchOutcome.Saved, undone);
        Assert.True(before.IsSameSearch((await app.OpenAsync(id))?.Search));
    }

    [Fact]
    public async Task Update_NothingToSave_OrAGoneSearch_IsRefused()
    {
        using var app = Create(ImageProvider());
        var text = new SearchDefinition("beach", FilterState.Empty, SortChoice.SearchDefault);
        var id = (await app.SaveAsync("Beach", text)).Id!.Value;

        Assert.Equal(SaveSearchOutcome.NothingToSave, await app.UpdateAsync(id, text with { Text = "  " }));
        Assert.Equal(SaveSearchOutcome.NotFound, await app.UpdateAsync(Id<SavedSearch>.New(), text));
        Assert.True(text.IsSameSearch((await app.OpenAsync(id))?.Search));
    }

    [Fact]
    public async Task Rename_FollowsTheNameRule_AndAllowsACaseChangeOfItsOwnName()
    {
        using var app = Create(ImageProvider());
        var text = new SearchDefinition("beach", FilterState.Empty, SortChoice.SearchDefault);
        var beach = (await app.SaveAsync("Beach", text)).Id!.Value;
        await app.SaveAsync("Cars", text with { Text = "car" });

        Assert.Equal(SaveSearchOutcome.NameTaken, await app.RenameAsync(beach, " cARS "));
        Assert.Equal(SaveSearchOutcome.InvalidName, await app.RenameAsync(beach, "  "));
        Assert.Equal(SaveSearchOutcome.InvalidName, await app.RenameAsync(beach, new string('a', SavedSearch.MaxNameLength + 1)));
        Assert.Equal(SaveSearchOutcome.NotFound, await app.RenameAsync(Id<SavedSearch>.New(), "Other"));
        Assert.Equal(SaveSearchOutcome.Saved, await app.RenameAsync(beach, "  BEACH  "));
        Assert.Equal("BEACH", (await app.OpenAsync(beach))?.Name);
    }

    [Fact]
    public async Task Delete_RemovesOnlyTheSavedSearch()
    {
        var item = await bed.AddItemAsync(1);
        using var app = Create(ImageProvider());
        var id = (await app.SaveAsync("Favorites", new SearchDefinition(string.Empty, SearchTestBed.FavoritesOnly, SortChoice.BrowseDefault))).Id!.Value;

        Assert.True(await app.DeleteAsync(id));
        Assert.False(await app.DeleteAsync(id));
        Assert.Null(await app.OpenAsync(id));
        Assert.NotNull(await bed.Library.Library.Items.GetAsync(item.Id, Token));
    }

    [Fact]
    public async Task List_IsSortedAToZIgnoringCase_WithTheKindAndDetail()
    {
        var first = await bed.AddItemAsync(1);
        using var app = Create(ImageProvider());
        var picture = new ReferenceImage(new AiImage(await File.ReadAllBytesAsync(SampleMedia.JpegWithExif, Token), "image/jpeg", "sea.jpg"), "sea.jpg");
        await app.SaveAsync("beach", new SearchDefinition("beach", FilterState.Empty, SortChoice.SearchDefault));
        await app.SaveAsync("Like sea", new SearchDefinition(string.Empty, FilterState.Empty, SortChoice.SearchDefault, Image: picture));
        await app.SaveAsync("Alike", new SearchDefinition(string.Empty, FilterState.Empty, SortChoice.SearchDefault, Similar: new SimilarSource(first.Id, "IMG_1.jpg")));

        var list = await app.ListAsync();

        Assert.Equal(["Alike", "beach", "Like sea"], list.Select(summary => summary.Name));
        Assert.Equal([SavedSearchKind.Similar, SavedSearchKind.Text, SavedSearchKind.Image], list.Select(summary => summary.Kind));
        Assert.Equal(["IMG_1.jpg", null, "sea.jpg"], list.Select(summary => summary.Detail));
        Assert.Equal([first.Id, null, null], list.Select(summary => summary.ItemId));
        Assert.Equal(first.FileModifiedAt, list[0].ItemModifiedAt);
    }

    [Theory]
    [InlineData("""UPDATE "saved_search" SET "image_copy" = zeroblob(0)""")]
    [InlineData("""UPDATE "saved_search" SET "image_copy" = NULL""")]
    [InlineData("""UPDATE "saved_search" SET "image_name" = NULL""")]
    public async Task List_AnImageSearchWithADamagedPicture_FallsBackToAText(string damage)
    {
        using var app = Create(ImageProvider());
        var picture = new ReferenceImage(new AiImage(await File.ReadAllBytesAsync(SampleMedia.JpegWithExif, Token), "image/jpeg", "sea.jpg"), "sea.jpg");
        await app.SaveAsync("Like sea", new SearchDefinition(string.Empty, FilterState.Empty, SortChoice.SearchDefault, Image: picture));
        await using (var db = await new LibraryConnectionFactory(bed.Library.Temporary.DatabasePath).CreateContextAsync(cancellationToken: Token))
        {
            await db.Database.ExecuteSqlRawAsync(damage, Token);
        }

        var summary = Assert.Single(await app.ListAsync());

        Assert.Equal(("Like sea", SavedSearchKind.Text, null), (summary.Name, summary.Kind, summary.Detail));
    }

    [Fact]
    public async Task Count_IsTheTotalOfTheSameSearch_OverTheWholeLibrary_AndNoneForAFindSimilarSearch()
    {
        var first = await bed.AddItemAsync(1, "beach day");
        await bed.AddItemAsync(2, "beach night");
        await bed.AddItemAsync(3, "mountain");
        using var app = Create(provider: null);
        var beach = (await app.SaveAsync("beach", new SearchDefinition("beach", FilterState.Empty, SortChoice.SearchDefault))).Id!.Value;
        var none = (await app.SaveAsync("none", new SearchDefinition("volcano", FilterState.Empty, SortChoice.SearchDefault))).Id!.Value;
        var alike = (await app.SaveAsync("alike", new SearchDefinition(string.Empty, FilterState.Empty, SortChoice.SearchDefault, Similar: new SimilarSource(first.Id, "IMG_1.jpg")))).Id!.Value;

        var shown = await app.SearchAsync(new SearchMediaQuery { Text = "beach" });

        Assert.Equal(2, shown.TotalCount);
        Assert.Equal(2, await app.CountAsync(beach));
        Assert.Equal(0, await app.CountAsync(none));
        Assert.Null(await app.CountAsync(alike));
        Assert.Null(await app.CountAsync(Id<SavedSearch>.New()));
    }

    private static FakeEmbeddingProvider ImageProvider() => new(dimension: Dimension, imageKey: _ => ReferenceKey);

    private async Task<ModelRegistration> RegisterAsync(IAiProvider provider) =>
        await bed.Library.Library.Models.GetOrAddAsync(provider.Model, bed.Library.Clock.GetUtcNow(), Token);

    private async Task<MediaItem> AddAsync(ModelRegistration model, int number, float similarity, string key = ReferenceKey)
    {
        var item = await bed.AddItemAsync(number);
        await bed.Library.Library.Embeddings.ReplaceAsync(
            item.Id,
            model.Id,
            [Embedding.Create(item.Id, model, EmbeddingKind.Image, SearchMediaQueryHandlerTests.Around(key, similarity), bed.Library.Clock.Tick())],
            Token);
        return item;
    }

    private TestApp Create(FakeEmbeddingProvider? provider)
    {
        var registry = new AiProviderRegistry(provider is null ? [] : [provider], bed.Library.Clock);
        var encoder = new SemanticQueryEncoder(registry, bed.Session, bed.Library.Clock);
        var converter = new SavedSearchConverter(bed.Session, encoder, new SearchImageCopier(), new FilterStateSerializer(SearchTestBed.Filters, NullLogger<FilterStateSerializer>.Instance));
        var search = new SearchMediaQueryHandler(bed.Index, encoder, SearchTestBed.Filters, SearchTestBed.Operators, NullLogger<SearchMediaQueryHandler>.Instance);
        return new TestApp(
            encoder,
            new SaveSearchCommandHandler(bed.Session, converter, bed.Library.Clock),
            new OpenSavedSearchQueryHandler(bed.Session, converter),
            new UpdateSavedSearchCommandHandler(bed.Session, converter, bed.Library.Clock),
            new RenameSavedSearchCommandHandler(bed.Session, bed.Library.Clock),
            new DeleteSavedSearchCommandHandler(bed.Session),
            new GetSavedSearchesQueryHandler(bed.Session),
            search,
            new CountSavedSearchQueryHandler(bed.Session, converter, new SearchSender(search)));
    }

    private sealed class TestApp(
        SemanticQueryEncoder encoder,
        SaveSearchCommandHandler save,
        OpenSavedSearchQueryHandler open,
        UpdateSavedSearchCommandHandler update,
        RenameSavedSearchCommandHandler rename,
        DeleteSavedSearchCommandHandler delete,
        GetSavedSearchesQueryHandler list,
        SearchMediaQueryHandler search,
        CountSavedSearchQueryHandler count) : IDisposable
    {
        public Task<SaveSearchResult> SaveAsync(string name, SearchDefinition definition) => save.Handle(new SaveSearchCommand(name, definition), Token);

        public Task<OpenedSavedSearch?> OpenAsync(Id<SavedSearch> id) => open.Handle(new OpenSavedSearchQuery(id), Token);

        public Task<SaveSearchOutcome> UpdateAsync(Id<SavedSearch> id, SearchDefinition definition) => update.Handle(new UpdateSavedSearchCommand(id, definition), Token);

        public Task<SaveSearchOutcome> RenameAsync(Id<SavedSearch> id, string name) => rename.Handle(new RenameSavedSearchCommand(id, name), Token);

        public Task<bool> DeleteAsync(Id<SavedSearch> id) => delete.Handle(new DeleteSavedSearchCommand(id), Token);

        public Task<IReadOnlyList<SavedSearchSummary>> ListAsync() => list.Handle(new GetSavedSearchesQuery(), Token);

        public Task<MediaSearchResults> SearchAsync(SearchMediaQuery query) => search.Handle(query, Token);

        public Task<int?> CountAsync(Id<SavedSearch> id) => count.Handle(new CountSavedSearchQuery(id), Token);

        public void Dispose() => encoder.Dispose();
    }
}

/// <summary>
/// Runs <see cref="SearchMediaQuery"/> with the real handler, for the use cases that send it, such as counting a saved search.
/// </summary>
/// <param name="search">The search handler.</param>
internal sealed class SearchSender(SearchMediaQueryHandler search) : FakeSender
{
    public override async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) =>
        request is SearchMediaQuery query ? (TResponse)(object)await search.Handle(query, cancellationToken) : await base.Send(request, cancellationToken);
}
