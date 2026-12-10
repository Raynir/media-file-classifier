using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Media;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.Suggestions;
using MediaFileClassifier.UseCases.Search.Suggestions.LoadSuggestionData;

namespace MediaFileClassifier.Infrastructure.Tests.Search;

/// <summary>
/// What the search suggestions load from a library (E09-S07-T01), and the metadata change event that reloads them.
/// </summary>
public sealed class SuggestionDataTests : IAsyncLifetime
{
    private LibraryTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await LibraryTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task Load_GivesTheTagsMostUsedFirst_TheCollectionsWithTheirPaths_TheFolders_AndTheFormats()
    {
        var items = Enumerable.Range(1, 3).Select(bed.NewItem).ToList();
        await bed.Library.Items.AddRangeAsync(items, Token);
        await bed.Library.Metadata.AddTagAsync([items[0].Id], TagName.From("beach party"), Token);
        await bed.Library.Metadata.AddTagAsync([.. items.Select(item => item.Id)], TagName.From("beach"), Token);
        await bed.Library.Metadata.AddTagAsync([items[0].Id, items[1].Id], TagName.From("sunset"), Token);
        var trips = Collection.Create("Trips", bed.Clock.GetUtcNow());
        var beach = Collection.Create("Beach", trips.Id, bed.Clock.GetUtcNow());
        await bed.Library.Collections.AddAsync(trips, Token);
        await bed.Library.Collections.AddAsync(beach, Token);
        await bed.Library.Collections.AddMembershipsAsync([new MembershipKey(beach.Id, items[2].Id)], bed.Clock.GetUtcNow(), Token);

        var data = await Handler().Handle(new LoadSuggestionDataQuery(), Token);

        // Each tag also by its other-language form (D348), which the tag filter matches as well.
        Assert.Equal([("beach", 3), ("пляж", 3), ("sunset", 2), ("закат", 2), ("beach party", 1)], data.Tags.Select(tag => (tag.Name, tag.ItemCount)));
        Assert.Equal(["Trips", "Trips/Beach"], data.Collections.Select(collection => string.Join('/', collection.Path)));
        Assert.Equal((beach.Id.ToString(), 1), (data.Collections[1].Value, data.Collections[1].ItemCount));
        Assert.Equal("Photos", Assert.Single(data.Folders).Name);
        Assert.Contains("jpeg", data.Formats);
    }

    [Fact]
    public async Task Load_WithoutALibrary_IsEmpty()
    {
        var data = await new LoadSuggestionDataQueryHandler(new TestSession(null), new FilterRegistry([])).Handle(new LoadSuggestionDataQuery(), Token);

        Assert.Same(SuggestionData.Empty, data);
    }

    [Fact]
    public async Task MetadataChanged_IsRaisedOncePerWrite_ForTagsValuesAndRemovedAiResults()
    {
        var item = bed.NewItem(1);
        await bed.Library.Items.AddAsync(item, Token);
        var raised = 0;
        bed.Library.Metadata.Changed += (_, _) => raised++;

        await bed.Library.Metadata.AddTagAsync([item.Id], TagName.From("beach"), Token);
        Assert.Equal(1, raised);
        await bed.Library.Metadata.RemoveTagAsync([item.Id], TagName.From("beach"), Token);
        Assert.Equal(2, raised);
        await bed.Library.Metadata.UpdateAsync(item.Id, metadata => metadata.EditValue(DescriptiveField.Title, FieldValue.FromText("Sea"), bed.Clock.Tick()), Token);
        Assert.Equal(3, raised);
        await bed.Library.Metadata.RemoveAiResultsAsync([item.Id], Token);
        Assert.Equal(4, raised);
    }

    [Fact]
    public async Task MetadataChanged_AListenerThatThrows_DoesNotFailTheWrite()
    {
        var item = bed.NewItem(1);
        await bed.Library.Items.AddAsync(item, Token);
        var later = 0;
        bed.Library.Metadata.Changed += (_, _) => throw new InvalidOperationException("listener");
        bed.Library.Metadata.Changed += (_, _) => later++;

        await bed.Library.Metadata.AddTagAsync([item.Id], TagName.From("beach"), Token);

        Assert.Equal(1, later);
        Assert.Contains((await bed.Library.Metadata.GetAsync(item.Id, Token)).GetEffectiveTags(), tag => tag.Tag.Value == "beach");
    }

    private LoadSuggestionDataQueryHandler Handler()
    {
        var session = new TestSession(bed.Library);
        return new LoadSuggestionDataQueryHandler(session, new FilterRegistry([new CollectionFilter(session), new FolderFilter(session), new FileFormatFilter(FormatTestSupport.CreateRegistry())]));
    }
}
