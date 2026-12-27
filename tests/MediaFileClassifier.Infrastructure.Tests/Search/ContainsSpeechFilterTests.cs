using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Transcripts;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;

namespace MediaFileClassifier.Infrastructure.Tests.Search;

/// <summary>
/// The Contains speech filter (E06-S09-T06, D892) against a real library: exactly the items with a stored speech
/// transcript, nothing for "no speech" and "no audio" results, and it combines with other conditions.
/// </summary>
public sealed class ContainsSpeechFilterTests : IAsyncLifetime
{
    private SearchTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await SearchTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task On_ReturnsExactlyTheItemsWithSpeech()
    {
        var items = await AddAsync(5);
        await StoreAsync(items[0], TranscriptKind.Speech);
        await StoreAsync(items[1], TranscriptKind.NoSpeech);
        await StoreAsync(items[2], TranscriptKind.NoAudio);
        await StoreAsync(items[3], TranscriptKind.Speech);

        Assert.Equal(
            new HashSet<Id<MediaItem>> { items[0].Id, items[3].Id },
            [.. await SearchAsync(true)]);
    }

    [Fact]
    public async Task No_LeavesTheItemsWithSpeechOut()
    {
        var items = await AddAsync(3);
        await StoreAsync(items[0], TranscriptKind.Speech);

        Assert.Equal(2, (await SearchAsync(false)).Count);
    }

    [Fact]
    public async Task On_AfterANewRunFindsNoSpeech_LeavesTheItemOut()
    {
        var items = await AddAsync(1);
        await StoreAsync(items[0], TranscriptKind.Speech);
        await StoreAsync(items[0], TranscriptKind.NoSpeech);

        Assert.Empty(await SearchAsync(true));
    }

    [Fact]
    public async Task On_InALibraryWithNoTranscripts_IsEmpty()
    {
        await AddAsync(2);

        Assert.Empty(await SearchAsync(true));
    }

    [Fact]
    public async Task On_ForADeletedItem_LeavesItOut()
    {
        var items = await AddAsync(2);
        await StoreAsync(items[0], TranscriptKind.Speech);
        await StoreAsync(items[1], TranscriptKind.Speech);
        await bed.Library.Library.Items.DeleteAsync(items[0].Id, Token);

        Assert.Equal([items[1].Id], await SearchAsync(true));
    }

    private async Task<List<MediaItem>> AddAsync(int count)
    {
        var items = Enumerable.Range(1, count).Select(bed.Library.NewItem).ToList();
        await bed.Library.Library.Items.AddRangeAsync(items, Token);
        return items;
    }

    private async Task StoreAsync(MediaItem item, TranscriptKind kind)
    {
        var run = AnalysisRun.Start(item.Id, AnalyzerKeys.Transcript, bed.Library.Model, null, bed.Library.Clock.Tick());
        run.Complete(bed.Library.Clock.Tick());
        var state = AnalyzerState.Done(item.Id, AnalyzerKeys.Transcript, run.Id, bed.Library.Clock.Tick());
        var now = bed.Library.Clock.Tick();
        var segments = kind == TranscriptKind.Speech ? new[] { (TimeSpan.Zero, TimeSpan.FromSeconds(4), "Hello there") } : [];
        var transcript = ItemTranscript.For(run, kind, "en", segments, now);
        await bed.Library.Library.AnalyzerStates.StoreTranscriptRunAsync(
            run,
            kind == TranscriptKind.Speech ? [AiFieldValue.For(run, DescriptiveField.Transcript, FieldValue.FromText(transcript.Text), null, now)] : [],
            1,
            state,
            transcript,
            false,
            Token);
    }

    private async Task<List<Id<MediaItem>>> SearchAsync(bool value)
    {
        var results = await bed.SearchAsync(new SearchQuery { Filter = new SearchFilter { Conditions = [new FilterCondition(new ContainsSpeechFilter(), new BooleanValue(value))] } });
        return [.. results.Hits.Select(hit => hit.ItemId)];
    }
}
