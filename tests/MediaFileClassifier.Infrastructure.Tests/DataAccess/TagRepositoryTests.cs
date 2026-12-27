using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// Tests for the tag overview (E07-S05-T01).
/// </summary>
public sealed class TagRepositoryTests : IAsyncLifetime
{
    private LibraryTestBed bed = null!;
    private int added;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await LibraryTestBed.CreateAsync();

    public async ValueTask DisposeAsync() => await bed.DisposeAsync();

    [Fact]
    public async Task Overview_CountsEachItemOncePerSource_MostUsedFirst()
    {
        var both = await AddAsync(["dog", "grass"]);
        await ChangeAsync(both, metadata => metadata.AddTag(TagName.From("Dog"), bed.Clock.Tick()));
        await AddAsync(["dog"]);
        var file = await AddAsync([]);
        await ChangeAsync(file, metadata => metadata.SetTechnicalTags([TagName.From("dog")], TagRuleSet.Empty, bed.Clock.Tick()));

        var overview = await bed.Library.Tags.GetOverviewAsync(Token);

        Assert.Equal(
            [
                new TagUsage(TagName.From("dog"), "собака", new TagCounts(3, 2, 1, 1)),
                new TagUsage(TagName.From("grass"), "трава", new TagCounts(1, 1, 0, 0)),
            ],
            overview);
        Assert.Equal(new TagCounts(3, 2, 1, 1), await bed.Library.Tags.CountItemsAsync([TagName.From("DOG"), TagName.From("grass"), TagName.From("dog")], Token));
        Assert.Equal(TagCounts.None, await bed.Library.Tags.CountItemsAsync([], Token));
        Assert.Equal(TagCounts.None, await bed.Library.Tags.CountItemsAsync([TagName.From("cat")], Token));
    }

    [Fact]
    public async Task Overview_LeavesOutWhatNoItemShows()
    {
        var rejected = await AddAsync(["dog", "blurry"]);
        await ChangeAsync(rejected, metadata => metadata.RejectTag(TagName.From("blurry"), bed.Clock.Tick()));
        var again = await AddAsync(["old"]);
        await AnalyzeAsync(again, ["dog"]);
        var excluded = await AddAsync(["secret"]);
        excluded.ChangeStatus(MediaItemStatus.Excluded, bed.Clock.Tick());
        await bed.Library.Items.UpdateAsync(excluded, Token);

        var usage = Assert.Single(await bed.Library.Tags.GetOverviewAsync(Token));

        Assert.Equal(("dog", new TagCounts(2, 2, 0, 0)), (usage.Tag.Value, usage.Counts));
    }

    [Fact]
    public async Task Overview_PrefersAWrittenForm()
    {
        await AddAsync(["dog"]);
        var written = await AddAsync([]);
        await ChangeAsync(written, metadata => metadata.AddTag(TagName.From("dog"), bed.Clock.Tick(), "пёс"));

        Assert.Equal("пёс", Assert.Single(await bed.Library.Tags.GetOverviewAsync(Token)).OtherForm);
    }

    [Fact]
    public async Task Overview_OfAnEmptyLibrary_IsEmpty() => Assert.Empty(await bed.Library.Tags.GetOverviewAsync(Token));

    private Task ChangeAsync(MediaItem item, Action<ItemMetadata> change) => bed.Library.Metadata.UpdateAsync(item.Id, change, Token);

    private async Task<MediaItem> AddAsync(string[] tags)
    {
        var item = bed.NewItem(++added);
        await bed.Library.Items.AddAsync(item, Token);
        if (tags.Length > 0)
        {
            await AnalyzeAsync(item, tags);
        }

        return item;
    }

    private async Task AnalyzeAsync(MediaItem item, string[] tags)
    {
        var run = AnalysisRun.Start(item.Id, AnalyzerKeys.Describer, bed.Model, "p1", bed.Clock.Tick());
        run.Complete(bed.Clock.Tick());
        var now = bed.Clock.GetUtcNow();
        await bed.Library.AnalyzerStates.ApplyRunAsync(
            run, [], [.. tags.Select(tag => TagAssignment.Ai(run, TagName.From(tag), 0.5, now))], 1, AnalyzerState.Done(item.Id, AnalyzerKeys.Describer, run.Id, now), Token);
    }
}
