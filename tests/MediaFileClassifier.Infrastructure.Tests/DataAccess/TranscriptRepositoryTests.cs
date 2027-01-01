using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Domain.Transcripts;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;
using MediaFileClassifier.UseCases.Search.Filters;
using Microsoft.Data.Sqlite;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// Tests for the transcript tables and the <c>transcript_segment_text</c> keyword index (E06-S09-T04): storing a
/// transcription run, reading it back, finding the segment that matched a search, and keeping the index in step with
/// replaced, deleted and rebuilt rows.
/// </summary>
public sealed class TranscriptRepositoryTests : IAsyncLifetime
{
    private LibraryTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await LibraryTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task StoreTranscriptRun_StoresTheSegmentsAndTheSearchableText()
    {
        var item = await AddItemAsync(1);

        await StoreAsync(item, "en", "We walked along the beach", "Then the dog swam");

        var stored = Assert.IsType<ItemTranscript>(await bed.Library.Transcripts.GetAsync(item.Id, Token));
        Assert.Equal(TranscriptKind.Speech, stored.Transcript.Kind);
        Assert.Equal("en", stored.Transcript.Language);
        Assert.Equal(["We walked along the beach", "Then the dog swam"], stored.Segments.Select(segment => segment.Text));
        Assert.Equal([TimeSpan.Zero, TimeSpan.FromSeconds(10)], stored.Segments.Select(segment => segment.Start));
        Assert.Equal([TimeSpan.FromSeconds(9.5), TimeSpan.FromSeconds(19.5)], stored.Segments.Select(segment => segment.End));
        var metadata = await bed.Library.Metadata.GetAsync(item.Id, Token);
        Assert.Equal("We walked along the beach\nThen the dog swam", metadata.GetEffectiveValues().Single(value => value.Field == DescriptiveField.Transcript).Value.Items[0]);
        Assert.Equal([item.Id], (await bed.Library.Search.FindKeywordMatchesAsync(SearchStoreTests.Search("swam"), Token)).Matches.Select(match => match.ItemId));
    }

    [Fact]
    public async Task Get_ItemNeverTranscribed_IsNull()
    {
        var item = await AddItemAsync(1);

        Assert.Null(await bed.Library.Transcripts.GetAsync(item.Id, Token));
    }

    [Theory]
    [InlineData(TranscriptKind.NoSpeech)]
    [InlineData(TranscriptKind.NoAudio)]
    public async Task StoreTranscriptRun_WithoutSpeech_ReplacesTheEarlierSpeech(TranscriptKind kind)
    {
        var item = await AddItemAsync(1);
        await StoreAsync(item, "en", "We walked along the beach");

        await StoreAsync(item, kind);

        var stored = Assert.IsType<ItemTranscript>(await bed.Library.Transcripts.GetAsync(item.Id, Token));
        Assert.Equal(kind, stored.Transcript.Kind);
        Assert.Null(stored.Transcript.Language);
        Assert.Empty(stored.Segments);
        Assert.Empty(await bed.Library.Transcripts.FindMatchingSegmentsAsync([item.Id], ["beach"], Token));
        Assert.Empty((await bed.Library.Search.FindKeywordMatchesAsync(SearchStoreTests.Search("beach"), Token)).Matches);
        Assert.Equal(0, await CountIndexRowsAsync());
    }

    [Fact]
    public async Task StoreTranscriptRun_Again_ReplacesTheSegmentsAndTheirIndexRows()
    {
        var item = await AddItemAsync(1);
        await StoreAsync(item, "en", "We walked along the beach", "Then the dog swam", "And we went home");

        await StoreAsync(item, "en", "A mountain road");

        Assert.Equal(["A mountain road"], (await bed.Library.Transcripts.GetAsync(item.Id, Token))!.Segments.Select(segment => segment.Text));
        Assert.Equal(1, await CountIndexRowsAsync());
        Assert.Empty(await bed.Library.Transcripts.FindMatchingSegmentsAsync([item.Id], ["beach"], Token));
        Assert.Equal(0, (await bed.Library.Transcripts.FindMatchingSegmentsAsync([item.Id], ["mountain"], Token))[item.Id].SegmentIndex);
    }

    [Fact]
    public async Task StoreTranscriptRun_Staged_ReplacesTheTranscriptButNotTheEffectiveText()
    {
        var item = await AddItemAsync(1);
        await StoreAsync(item, "en", "We walked along the beach");

        await StoreAsync(item, "en", ["A mountain road"], staged: true);

        Assert.Equal(["A mountain road"], (await bed.Library.Transcripts.GetAsync(item.Id, Token))!.Segments.Select(segment => segment.Text));
        var metadata = await bed.Library.Metadata.GetAsync(item.Id, Token);
        Assert.Equal("We walked along the beach", metadata.GetEffectiveValues().Single(value => value.Field == DescriptiveField.Transcript).Value.Items[0]);
    }

    [Fact]
    public async Task StoreTranscriptRun_AnotherRunsTranscript_IsRejected()
    {
        var item = await AddItemAsync(1);
        var (run, state) = NewRun(item);
        var other = AnalysisRun.Start(item.Id, AnalyzerKeys.Transcript, bed.Model, null, bed.Clock.Tick());
        var transcript = ItemTranscript.For(other, TranscriptKind.NoSpeech, null, [], bed.Clock.Tick());

        await Assert.ThrowsAsync<ArgumentException>(() => bed.Library.AnalyzerStates.StoreTranscriptRunAsync(run, [], 1, state, transcript, false, Token));
        Assert.Null(await bed.Library.Transcripts.GetAsync(item.Id, Token));
    }

    [Fact]
    public async Task OtherMetadataChange_KeepsTheTranscript()
    {
        var item = await AddItemAsync(1);
        await StoreAsync(item, "en", "We walked along the beach");

        // A metadata write rewrites the item's runs; the transcript isn't tied to them.
        await bed.Library.Metadata.UpdateAsync(item.Id, metadata => metadata.AddTag(TagName.From("holiday"), bed.Clock.Tick()), Token);

        Assert.Single((await bed.Library.Transcripts.GetAsync(item.Id, Token))!.Segments);
        Assert.Single(await bed.Library.Transcripts.FindMatchingSegmentsAsync([item.Id], ["beach"], Token));
    }

    [Fact]
    public async Task DeletingTheItem_DeletesTheTranscriptSegmentsAndIndexRows()
    {
        var item = await AddItemAsync(1);
        var kept = await AddItemAsync(2);
        await StoreAsync(item, "en", "We walked along the beach", "Then the dog swam");
        await StoreAsync(kept, "en", "A beach in the rain");

        Assert.True(await bed.Library.Items.DeleteAsync(item.Id, Token));

        Assert.Null(await bed.Library.Transcripts.GetAsync(item.Id, Token));
        Assert.Equal(1, await ScalarAsync("""SELECT count(*) FROM "transcript_segment" """));
        Assert.Equal(1, await ScalarAsync("""SELECT count(*) FROM "transcript" """));
        Assert.Equal(1, await CountIndexRowsAsync());
        Assert.Equal([kept.Id], (await bed.Library.Transcripts.FindMatchingSegmentsAsync([item.Id, kept.Id], ["beach"], Token)).Keys);
    }

    [Fact]
    public async Task FindMatchingSegments_PicksTheSegmentThatMatchesBest()
    {
        var item = await AddItemAsync(1);
        await StoreAsync(item, "en", "The weather was fine", "A dog ran past", "The dog ran along the beach", "Back to the car");

        var matches = await bed.Library.Transcripts.FindMatchingSegmentsAsync([item.Id], ["dog", "beach"], Token);

        Assert.Equal(new TranscriptSegmentMatch(2, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(29.5)), matches[item.Id]);
    }

    [Theory]
    [InlineData("bea", 1)]
    [InlineData("собаки", 2)]
    [InlineData("ёлка", 3)]
    [InlineData("ЕЛКОЙ", 3)]
    [InlineData("BEACH", 1)]
    public async Task FindMatchingSegments_MatchesAsSearchDoes(string term, int segment)
    {
        var item = await AddItemAsync(1);
        await StoreAsync(item, "ru", "Intro", "At the beach", "Мы гуляли с собакой", "Новогодняя елка");

        var matches = await bed.Library.Transcripts.FindMatchingSegmentsAsync([item.Id], [term], Token);

        Assert.Equal(segment, matches[item.Id].SegmentIndex);
    }

    [Fact]
    public async Task FindMatchingSegments_LeavesOutItemsWithoutAMatchingSegment()
    {
        var spoken = await AddItemAsync(1);
        var other = await AddItemAsync(2);
        var silent = await AddItemAsync(3);
        var untranscribed = await AddItemAsync(4);
        await StoreAsync(spoken, "en", "A beach");
        await StoreAsync(other, "en", "A mountain");
        await StoreAsync(silent, TranscriptKind.NoSpeech);

        var matches = await bed.Library.Transcripts.FindMatchingSegmentsAsync([spoken.Id, other.Id, silent.Id, untranscribed.Id], ["beach"], Token);

        Assert.Equal([spoken.Id], matches.Keys);
    }

    [Theory]
    [InlineData]
    [InlineData("")]
    [InlineData("--", "!")]
    public async Task FindMatchingSegments_NoSearchableWord_FindsNothing(params string[] terms)
    {
        var item = await AddItemAsync(1);
        await StoreAsync(item, "en", "A beach");

        Assert.Empty(await bed.Library.Transcripts.FindMatchingSegmentsAsync([item.Id], terms, Token));
        Assert.Empty(await bed.Library.Transcripts.FindMatchingSegmentsAsync([], ["beach"], Token));
    }

    [Fact]
    public async Task FindMatchingSegments_QuotesAndOperators_AreReadAsWords()
    {
        var item = await AddItemAsync(1);
        await StoreAsync(item, "en", "He said \"no\" OR yes");

        var matches = await bed.Library.Transcripts.FindMatchingSegmentsAsync([item.Id], ["\"no\"", "OR", "NEAR(", "*"], Token);

        Assert.Equal(0, matches[item.Id].SegmentIndex);
    }

    [Fact]
    public async Task Rebuild_RefillsAnEmptiedSegmentIndex()
    {
        var item = await AddItemAsync(1);
        await StoreAsync(item, "ru", "Intro", "Мы гуляли с собакой");
        await ExecuteAsync("""DELETE FROM "transcript_segment_text"; INSERT INTO "transcript_segment_text" ("rowid", "text") VALUES (999, 'stray');""");

        await bed.Library.Search.RebuildAsync(cancellationToken: Token);

        Assert.Equal(2, await CountIndexRowsAsync());
        Assert.Equal(1, (await bed.Library.Transcripts.FindMatchingSegmentsAsync([item.Id], ["собаки"], Token))[item.Id].SegmentIndex);
        Assert.Empty(await bed.Library.Transcripts.FindMatchingSegmentsAsync([item.Id], ["stray"], Token));
    }

    [Fact]
    public async Task DroppedSegmentIndex_NeedsARebuild_WhichRecreatesIt()
    {
        var item = await AddItemAsync(1);
        await StoreAsync(item, "en", "A beach");
        await ExecuteAsync("""DROP TRIGGER "transcript_segment_delete"; DROP TABLE "transcript_segment_text";""");

        Assert.True(await bed.Library.Search.IsRebuildNeededAsync(Token));
        await bed.Library.Search.RebuildAsync(cancellationToken: Token);

        Assert.False(await bed.Library.Search.IsRebuildNeededAsync(Token));
        Assert.Single(await bed.Library.Transcripts.FindMatchingSegmentsAsync([item.Id], ["beach"], Token));
        Assert.True(await bed.Library.Items.DeleteAsync(item.Id, Token));
        Assert.Equal(0, await CountIndexRowsAsync());
    }

    [Fact]
    public async Task GetOutdated_Transcripts_FindsOtherModelRunsAndIndexedVideosNeverTranscribed()
    {
        var other = ModelRegistration.Create("native:whisper", "whisper-tiny", "1.0", null, null, LibraryTestBed.Start);
        var current = ModelRegistration.Create("native:whisper", "whisper-small", "1.0", null, null, LibraryTestBed.Start);
        await bed.Library.Models.AddAsync(other, Token);
        await bed.Library.Models.AddAsync(current, Token);
        var sameModel = await AddVideoAsync(1);
        var otherModel = await AddVideoAsync(2);
        var never = await AddVideoAsync(3);
        var pending = await AddVideoAsync(4, MediaItemStatus.Pending);
        var missing = await AddVideoAsync(5, MediaItemStatus.Missing);
        var failedForGood = await AddVideoAsync(6);
        var image = await AddItemAsync(7);
        await StoreAsync(sameModel, "en", "one", current);
        await StoreAsync(otherModel, "en", "two", model: other);
        await bed.Library.AnalyzerStates.SetAsync(
            [AnalyzerState.Failed(failedForGood.Id, AnalyzerKeys.Transcript, AnalyzerReasons.AudioFailed, null, null, isRetryable: false, bed.Clock.Tick())],
            Token);

        var outdated = await bed.Library.AnalyzerStates.GetOutdatedAsync(
            [new AnalyzerProvenance(AnalyzerKeys.Transcript, "native:whisper", "whisper-small", "1.0", null)],
            Token);

        Assert.Equivalent(new[] { otherModel.Id, never.Id }, outdated.For(AnalyzerKeys.Transcript), strict: true);
        Assert.DoesNotContain(pending.Id, outdated.ItemIds);
        Assert.DoesNotContain(missing.Id, outdated.ItemIds);
        Assert.DoesNotContain(image.Id, outdated.ItemIds);

        // The browser's filter finds the same items, so the dashboard counts what Analyze queues.
        var registry = new FilterRegistry([new OutdatedAnalysisFilter(new Provenance(new AnalyzerProvenance(AnalyzerKeys.Transcript, "native:whisper", "whisper-small", "1.0", null)))]);
        var filter = FilterState.Empty.Set(OutdatedAnalysisFilter.FilterId, new BooleanValue(true)).ApplyTo(new SearchFilter(), registry);
        var found = await bed.Library.Search.ListAsync(filter, SortMode.Name, false, 0, 10, cancellationToken: Token);
        Assert.Equivalent(new[] { otherModel.Id, never.Id }, found.Documents.Select(document => document.ItemId), strict: true);
    }

    [Fact]
    public async Task GetOutdated_Transcripts_VideoWithRetryableFailureCanBeTranscribed()
    {
        var video = await AddVideoAsync(1);
        await bed.Library.AnalyzerStates.SetAsync(
            [AnalyzerState.Failed(video.Id, AnalyzerKeys.Transcript, AnalyzerReasons.FfmpegUnavailable, null, null, isRetryable: true, bed.Clock.Tick())],
            Token);

        var outdated = await bed.Library.AnalyzerStates.GetOutdatedAsync(
            [new AnalyzerProvenance(AnalyzerKeys.Transcript, "native:whisper", "whisper-small", "1.0", null)],
            Token);

        Assert.Equal([video.Id], outdated.For(AnalyzerKeys.Transcript));
    }

    [Fact]
    public async Task GetOutdated_Transcripts_VideoWithOnlyAStagedRun_IsNotUntranscribed()
    {
        var current = ModelRegistration.Create("native:whisper", "whisper-small", "1.0", null, null, LibraryTestBed.Start);
        await bed.Library.Models.AddAsync(current, Token);
        var video = await AddVideoAsync(1);
        await StoreAsync(video, "en", ["A mountain road"], staged: true, current);

        var outdated = await bed.Library.AnalyzerStates.GetOutdatedAsync(
            [new AnalyzerProvenance(AnalyzerKeys.Transcript, "native:whisper", "whisper-small", "1.0", null)],
            Token);

        Assert.DoesNotContain(video.Id, outdated.ItemIds);
    }

    [Fact]
    public async Task FilterTranscribed_KeepsTheItemsWithATranscriptOfAnyKind()
    {
        var speech = await AddVideoAsync(1);
        var noSpeech = await AddVideoAsync(2);
        var never = await AddVideoAsync(3);
        await StoreAsync(speech, "en", "one");
        await StoreAsync(noSpeech, TranscriptKind.NoSpeech);

        var found = await bed.Library.Transcripts.FilterTranscribedAsync([speech.Id, noSpeech.Id, never.Id, speech.Id], Token);

        Assert.Equivalent(new[] { speech.Id, noSpeech.Id }, found, strict: true);
        Assert.Empty(await bed.Library.Transcripts.FilterTranscribedAsync([], Token));
    }

    private async Task<MediaItem> AddVideoAsync(int number, MediaItemStatus status = MediaItemStatus.Indexed)
    {
        var item = MediaItem.Discover(
            bed.Folder.Id,
            RelativePath.From($"clips/VID_{number:D5}.mp4"),
            MediaType.Video,
            5000 + number,
            LibraryTestBed.Start.AddDays(-number),
            LibraryTestBed.Start.AddDays(-number).AddHours(1),
            (UInt128)number * 104729,
            LibraryTestBed.Start);
        // Discovered items become Pending first; Indexed and Missing follow from there.
        item.ChangeStatus(MediaItemStatus.Pending, bed.Clock.Tick());
        if (status != MediaItemStatus.Pending)
        {
            item.ChangeStatus(status, bed.Clock.Tick());
        }
        await bed.Library.Items.AddAsync(item, Token);
        return item;
    }

    private async Task<MediaItem> AddItemAsync(int number)
    {
        var item = bed.NewItem(number);
        await bed.Library.Items.AddAsync(item, Token);
        return item;
    }

    private (AnalysisRun Run, AnalyzerState State) NewRun(MediaItem item, ModelRegistration? model = null)
    {
        var run = AnalysisRun.Start(item.Id, AnalyzerKeys.Transcript, model ?? bed.Model, null, bed.Clock.Tick());
        run.Complete(bed.Clock.Tick());
        return (run, AnalyzerState.Done(item.Id, AnalyzerKeys.Transcript, run.Id, bed.Clock.Tick()));
    }

    private Task StoreAsync(MediaItem item, string language, params string[] segments) => StoreAsync(item, language, segments, staged: false);

    private Task StoreAsync(MediaItem item, string language, string segment, ModelRegistration model) => StoreAsync(item, language, [segment], staged: false, model);

    // Segment i runs from 10·i s to 10·i + 9.5 s.
    private async Task StoreAsync(MediaItem item, string language, string[] segments, bool staged, ModelRegistration? model = null)
    {
        var (run, state) = NewRun(item, model);
        var now = bed.Clock.Tick();
        var transcript = ItemTranscript.For(
            run,
            TranscriptKind.Speech,
            language,
            [.. segments.Select((text, index) => (TimeSpan.FromSeconds(10 * index), TimeSpan.FromSeconds((10 * index) + 9.5), text))],
            now);
        await bed.Library.AnalyzerStates.StoreTranscriptRunAsync(
            run,
            [AiFieldValue.For(run, DescriptiveField.Transcript, FieldValue.FromText(transcript.Text), null, now)],
            1,
            state,
            transcript,
            staged,
            Token);
    }

    private async Task StoreAsync(MediaItem item, TranscriptKind kind)
    {
        var (run, state) = NewRun(item);
        await bed.Library.AnalyzerStates.StoreTranscriptRunAsync(run, [], 1, state, ItemTranscript.For(run, kind, "en", [], bed.Clock.Tick()), false, Token);
    }

    private Task<long> CountIndexRowsAsync() => ScalarAsync("""SELECT count(*) FROM "transcript_segment_text" """);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Test SQL from constants.")]
    private async Task<long> ScalarAsync(string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={bed.Library.Layout.DatabasePath}");
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)(await command.ExecuteScalarAsync(Token))!;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Test SQL from constants.")]
    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={bed.Library.Layout.DatabasePath}");
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(Token);
    }

    private sealed class Provenance(params AnalyzerProvenance[] current) : IAnalysisProvenanceSource
    {
        public IReadOnlyList<AnalyzerProvenance> GetCurrent() => current;
    }
}
