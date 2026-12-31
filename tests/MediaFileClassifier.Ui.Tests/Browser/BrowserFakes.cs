#pragma warning disable RS0030 // simulated blocking work of a fake, MFC-1137; wall-clock reads in test data or the real clock for the code under test, MFC-1137
using Avalonia.Threading;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.ThumbnailTileSize;

namespace MediaFileClassifier.Ui.Tests.Browser;

/// <summary>
/// Results made up on the fly, answered synchronously, so the grid can be tested with 100k of them.
/// </summary>
internal sealed class FakeResultSource : IMediaResultSource, IResultAnnotations
{
    private static readonly DateTimeOffset Modified = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly List<Id<MediaItem>> ids = [];
    private DateTimeOffset clock = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public FakeResultSource(int count) => Resize(count);

    /// <summary>
    /// Gets why items are in the results, as a search would say (E09-S06); empty for browsing.
    /// </summary>
    public Dictionary<Id<MediaItem>, ResultMatch> Matches { get; } = [];

    public ResultMatch? GetMatch(Id<MediaItem> itemId) => Matches.GetValueOrDefault(itemId);

    public event EventHandler? Changed;

    public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public int PageRequests { get; private set; }

    public int IdRequests { get; private set; }

    /// <summary>
    /// Gets or sets a task the existence check waits for, to test gestures made while a refresh runs.
    /// </summary>
    public Task ExistingGate { get; set; } = Task.CompletedTask;

    public Func<int, MediaItemSummary>? Override { get; set; }

    public Exception? IdsFailure { get; set; }

    public object ResultsKey { get; set; } = new();

    public int EmptyIdAnswers { get; set; }

    public IReadOnlyList<Id<MediaItem>> Ids => ids;

    public static MediaItemSummary Summary(Id<MediaItem> id, int index, MediaItemStatus status = MediaItemStatus.Indexed) =>
        new(id, $"IMG_{index:D6}.jpg", "jpg", MediaType.Image, 2048, Modified, status, null, null, false);

    /// <summary>
    /// Inserts new results at the top, as an import does in newest-first order.
    /// </summary>
    public void InsertAtTop(int count)
    {
        ids.InsertRange(0, NewIds(count));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Resize(int count)
    {
        ids.Clear();
        ids.AddRange(NewIds(count));
    }

    /// <summary>
    /// Removes results, as deleting items does.
    /// </summary>
    public void Remove(params Id<MediaItem>[] removed)
    {
        ids.RemoveAll(removed.Contains);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Moves a result to another place without raising <see cref="Changed"/>, as an edited value of the sorted field does.
    /// </summary>
    public void Move(int from, int to)
    {
        var id = ids[from];
        ids.RemoveAt(from);
        ids.Insert(to, id);
    }

    public Task<int> CountAsync(CancellationToken cancellationToken) => Task.FromResult(ids.Count);

    public Task<IReadOnlyList<MediaItemSummary>> GetPageAsync(int offset, int limit, CancellationToken cancellationToken)
    {
        PageRequests++;
        return Task.FromResult<IReadOnlyList<MediaItemSummary>>(
            [.. Enumerable.Range(offset, Math.Max(0, Math.Min(limit, ids.Count - offset))).Select(index => Override?.Invoke(index) ?? Summary(ids[index], index))]);
    }

    public Task<int> PositionOfAsync(Id<MediaItem> itemId, CancellationToken cancellationToken) => Task.FromResult(ids.IndexOf(itemId));

    public Task<IReadOnlyList<Id<MediaItem>>> GetIdsAsync(int offset, int limit, Id<MediaItem>? newest, CancellationToken cancellationToken)
    {
        IdRequests++;
        if (IdsFailure is { } failure)
        {
            return Task.FromException<IReadOnlyList<Id<MediaItem>>>(failure);
        }

        if (EmptyIdAnswers > 0)
        {
            EmptyIdAnswers--;
            return Task.FromResult<IReadOnlyList<Id<MediaItem>>>([]);
        }

        var start = newest is { } boundary ? ids.FindIndex(id => id.Value.CompareTo(boundary.Value) <= 0) : 0;
        return Task.FromResult<IReadOnlyList<Id<MediaItem>>>(start < 0 ? [] : [.. ids.Skip(start + offset).Take(limit)]);
    }

    public async Task<IReadOnlySet<Id<MediaItem>>> GetExistingIdsAsync(IReadOnlyCollection<Id<MediaItem>> wanted, CancellationToken cancellationToken)
    {
        var existing = ids.Where(wanted.Contains).ToHashSet();
        await ExistingGate;
        return existing;
    }

    // Newest first, with UUIDv7 IDs a millisecond apart, so ID order is result order as in a library.
    private List<Id<MediaItem>> NewIds(int count)
    {
        var created = Enumerable.Range(0, count).Select(_ => new Id<MediaItem>(Guid.CreateVersion7(clock = clock.AddMilliseconds(1)))).ToList();
        created.Reverse();
        return created;
    }
}

/// <summary>
/// A thumbnail cache whose files the test sets.
/// </summary>
internal sealed class FakeThumbnailCache : IThumbnailCache
{
    public Dictionary<(Id<MediaItem> Id, ThumbnailSize Size), string> Files { get; } = [];

    public string? Find(LibraryLayout library, Id<MediaItem> itemId, ThumbnailSize size, DateTimeOffset sourceModifiedAt) =>
        Files.GetValueOrDefault((itemId, size));

    public Task<ThumbnailOutcome> GenerateAsync(LibraryLayout library, MediaContent content, MediaFormatDetection format, TechnicalMetadata metadata, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public void Invalidate(LibraryLayout library, Id<MediaItem> itemId) => throw new NotSupportedException();

    public int Clear(LibraryLayout library, CancellationToken cancellationToken = default) => 0;
}

/// <summary>
/// A session with an open library that only has a layout, or with none.
/// </summary>
internal sealed class FakeBrowserSession(bool open = true) : ILibrarySession
{
    public event EventHandler? CurrentChanged;

    public IOpenLibrary? Current { get; private set; } = open ? new LayoutOnlyLibrary() : null;

    public Task SetCurrentAsync(IOpenLibrary? library)
    {
        Current = library;
        CurrentChanged?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    private sealed class LayoutOnlyLibrary : IOpenLibrary
    {
        public LibraryLayout Layout { get; } = LibraryLayout.For(Path.GetTempPath(), "browser-tests");

        public Library Library { get; } = Library.Create("browser-tests", DateTimeOffset.UnixEpoch);

        // FolderStatusChanges reads this when it is created; it only watches it for status changes.
        public IFolderRepository Folders => null!;

        // LibraryItemsSource, which the search box needs, reads this when it is created; it only watches it for changes.
        public IMediaItemRepository Items => null!;

        // The suggestion data watches this for changes.
        public IItemMetadataRepository Metadata => null!;

        public IModelRegistrationRepository Models => throw new NotSupportedException();

        public IJobRepository Jobs => throw new NotSupportedException();

        public IKeyframeRepository Keyframes => throw new NotSupportedException();

        public IAnalyzerStateRepository AnalyzerStates => throw new NotSupportedException();

        public IMetadataHistoryRepository MetadataHistory => null!;

        public ICustomFieldRepository CustomFields => null!;

        public ITagRuleRepository TagRules { get; } = new MediaFileClassifier.Testing.FakeTagRules();

        public ITagRepository Tags => null!;

        public ITagOperationRepository TagOperations => null!;

        public IActivityRepository Activity { get; } = new MediaFileClassifier.Testing.Activity.InMemoryActivityRepository();

        // LibraryStatisticsMonitor reads this to watch for group changes; nothing here changes.
        public IDuplicateGroupRepository Duplicates => null!;

        public IDuplicateResolutionRepository DuplicateResolutions => null!;

        public ICollectionRepository Collections => null!;

        public ISavedSearchRepository SavedSearches => null!;

        public ITranscriptRepository Transcripts => null!;

        public ISearchHistoryRepository SearchHistory { get; } = new Search.History.FakeSearchHistoryEvents();

        public IVisualDuplicateRepository VisualDuplicates => throw new NotSupportedException();

        public IItemPairRepository Pairs { get; } = new MediaFileClassifier.Testing.Libraries.InMemoryItemPairRepository();

        public MediaFileClassifier.Infrastructure.Abstractions.Sidecars.ISidecarChangeReader SidecarChanges { get; } = new MediaFileClassifier.Testing.Libraries.EmptySidecarChangeReader();

        public Infrastructure.Abstractions.Review.IReviewQueue ReviewQueue => throw new NotSupportedException();

        public MediaFileClassifier.Infrastructure.Abstractions.Repositories.IEmbeddingRepository Embeddings => throw new NotSupportedException();

        public MediaFileClassifier.Infrastructure.Abstractions.Search.ISearchStore Search => throw new NotSupportedException();

        public ILibraryMaintenance Maintenance => throw new NotSupportedException();

        public MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.ILibraryPackageWriter PackageWriter => throw new NotSupportedException();

        public MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.ILibraryPackageMerger PackageMerger => throw new NotSupportedException();

        public MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.IPackageImportReportStore ImportReport => throw new NotSupportedException();

        public Task UpdateLibraryAsync(Library library, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task UpdateSettingsAsync(Func<LibrarySettings, LibrarySettings> change, CancellationToken cancellationToken = default)
        {
            Library.ChangeSettings(change(Library.Settings), DateTimeOffset.UnixEpoch);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

/// <summary>
/// A job system whose scheduler records the boosts.
/// </summary>
internal sealed class FakeJobSystem : IJobSystem
{
    private readonly BoostRecorder scheduler = new();

    public IJobScheduler? Current => scheduler;

    public List<IReadOnlyCollection<Id<MediaItem>>> Boosts => scheduler.Boosts;

    public Task<IJobScheduler> StartAsync(IOpenLibrary library, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task StopAsync() => Task.CompletedTask;

    public Task<int> CountPendingAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);

    private sealed class BoostRecorder : IJobScheduler
    {
        public List<IReadOnlyCollection<Id<MediaItem>>> Boosts { get; } = [];

        public IOpenLibrary Library => throw new NotSupportedException();

        public bool IsPaused => false;

        public void Boost(IReadOnlyCollection<Id<MediaItem>> itemIds) => Boosts.Add([.. itemIds]);

        public Task<Id<ProcessingJob>> EnqueueJobAsync(JobRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> EnqueueWorkAsync(Id<ProcessingJob> jobId, IReadOnlyList<WorkItemRequest> workItems, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> AppendWorkAsync(Id<ProcessingJob> jobId, IReadOnlyList<WorkItemRequest> workItems, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> CancelJobAsync(Id<ProcessingJob> jobId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public int GetPoolLimit(ResourcePool pool) => 1;

        public void SetPoolLimit(ResourcePool pool, int limit)
        {
        }

        public void Resume()
        {
        }

        public event EventHandler? PauseChanged
        {
            add { }
            remove { }
        }

        public void Pause()
        {
        }

        public bool IsPoolPaused(ResourcePool pool) => false;

        public void PausePool(ResourcePool pool)
        {
        }

        public void ResumePool(ResourcePool pool)
        {
        }

        public IDisposable HoldPool(ResourcePool pool) => throw new NotSupportedException();

        public bool IsPoolHeld(ResourcePool pool) => false;

        public Task<bool> RunNowAsync(Id<ProcessingJob> jobId, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public bool IsRunNow(Id<ProcessingJob> jobId) => false;

        public Task<bool> PauseJobAsync(Id<ProcessingJob> jobId, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<bool> ResumeJobAsync(Id<ProcessingJob> jobId, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public void ReleaseParked()
        {
        }
    }
}

/// <summary>
/// Answers the tile size requests from memory, synchronously.
/// </summary>
internal sealed class FakeTileSizeSender : FakeSender
{
    public int? StoredSize { get; set; } = LibrarySettings.DefaultThumbnailTileSize;

    public List<int> Saved { get; } = [];

    protected override object? Handle(object request)
    {
        switch (request)
        {
            case GetThumbnailTileSizeQuery:
                return StoredSize;
            case SetThumbnailTileSizeCommand command:
                Saved.Add(command.Size);
                StoredSize = command.Size;
                return null;
            default:
                throw new NotSupportedException();
        }
    }
}

/// <summary>
/// Records the items opened.
/// </summary>
internal sealed class FakeItemOpener : IItemOpener
{
    public List<Id<MediaItem>> Opened { get; } = [];

    public List<Id<MediaItem>> Viewed { get; } = [];

    public Task<bool> OpenAsync(Id<MediaItem> itemId)
    {
        Opened.Add(itemId);
        return Task.FromResult(true);
    }

    public Task<bool> ViewAsync(Id<MediaItem> itemId)
    {
        Viewed.Add(itemId);
        return Task.FromResult(true);
    }
}

/// <summary>
/// Runs the UI thread's queued work until a condition holds, for work that finishes on the thread pool. It is the
/// synchronous twin of <see cref="TestWait"/> for test bodies that can't await (it keeps the dispatcher running while
/// it polls) and times out like it, with the same CI multiplier.
/// </summary>
internal static class Pump
{
    public static void Until(Func<bool> condition)
    {
        var limit = TestWait.Scale(TestWait.DefaultTimeout);
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(waited.Elapsed < limit, $"Timed out after {limit.TotalSeconds:0.#} s waiting on the UI thread.");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
    }

    public static void For(TimeSpan duration)
    {
        var deadline = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
    }
}
