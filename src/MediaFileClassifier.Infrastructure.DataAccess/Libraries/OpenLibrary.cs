using System.Diagnostics.CodeAnalysis;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;
using MediaFileClassifier.Infrastructure.DataAccess.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Review;
using MediaFileClassifier.Infrastructure.DataAccess.Search;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.DataAccess.Libraries;

/// <summary>
/// A library this app instance has open: its lock, its writer and its repositories.
/// </summary>
[SuppressMessage(
    "Usage",
    "CA2213:Disposable fields should be disposed",
    Justification = "A settings change may still wait on or release the gate while the library closes; the semaphore holds no handle that needs disposing.")]
internal sealed class OpenLibrary : IOpenLibrary
{
    private readonly LibraryMaintenance maintenance;
    private readonly LibraryConnectionFactory connections;
    private readonly LibraryWriter writer;
    private readonly LibraryLock heldLock;
    private readonly TimeProvider timeProvider;
    private readonly SemaphoreSlim settingsGate = new(1, 1);
    private int disposed;

    private OpenLibrary(
        LibraryLayout layout,
        Library library,
        LibraryConnectionFactory connections,
        LibraryWriter writer,
        LibraryLock heldLock,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory)
    {
        Layout = layout;
        Library = library;
        this.connections = connections;
        this.writer = writer;
        this.heldLock = heldLock;
        this.timeProvider = timeProvider;
        Folders = new FolderRepository(connections, writer);
        var items = new MediaItemRepository(connections, writer, timeProvider, loggerFactory.CreateLogger<MediaItemRepository>());
        Items = items;
        Pairs = new ItemPairRepository(connections, writer, items);
        SidecarChanges = new SidecarChangeReader(connections);
        var metadata = new ItemMetadataRepository(connections, writer, timeProvider, loggerFactory.CreateLogger<ItemMetadataRepository>());
        Metadata = metadata;
        MetadataHistory = new MetadataHistoryRepository(connections, writer, metadata, timeProvider);
        CustomFields = new CustomFieldRepository(connections, writer, metadata, timeProvider);
        var tagRules = new TagRuleRepository(connections, writer, loggerFactory.CreateLogger<TagRuleRepository>());
        TagRules = tagRules;
        TagOperations = new TagOperationRepository(connections, writer, tagRules);
        Tags = new TagRepository(connections);
        Models = new ModelRegistrationRepository(connections, writer);
        Jobs = new JobRepository(connections, writer);
        Keyframes = new KeyframeRepository(connections, writer);
        var states = new AnalyzerStateRepository(connections, writer, timeProvider);
        AnalyzerStates = states;
        Activity = new ActivityRepository(connections, writer);
        var duplicates = new DuplicateGroupRepository(connections, writer, loggerFactory.CreateLogger<DuplicateGroupRepository>());
        Duplicates = duplicates;
        VisualDuplicates = new VisualDuplicateRepository(connections, writer, duplicates);
        ReviewQueue = new ReviewQueue(connections);
        DuplicateResolutions = new DuplicateResolutionRepository(connections, writer, duplicates, loggerFactory.CreateLogger<DuplicateResolutionRepository>());
        var collections = new CollectionRepository(connections, writer, loggerFactory.CreateLogger<CollectionRepository>());
        Collections = collections;
        var savedSearches = new SavedSearchRepository(connections, writer, loggerFactory.CreateLogger<SavedSearchRepository>());
        SavedSearches = savedSearches;
        Transcripts = new TranscriptRepository(connections);
        SearchHistory = new SearchHistoryRepository(connections, writer, loggerFactory.CreateLogger<SearchHistoryRepository>());
        var embeddings = new EmbeddingRepository(connections, writer);
        Embeddings = embeddings;
        Search = new SearchStore(connections, writer);
        maintenance = new LibraryMaintenance(connections, writer);
        PackageWriter = new LibraryPackageWriter(connections, timeProvider);
        var importReport = new PackageImportReportStore(connections, writer, loggerFactory.CreateLogger<PackageImportReportStore>());
        ImportReport = importReport;
        PackageMerger = new LibraryPackageMerger(
            writer,
            timeProvider,
            () => Library.Settings.RetainedPreviousRuns,
            async commit =>
            {
                items.RaiseChanged();
                metadata.RaiseChanged();
                states.RaiseChanged();
                if (commit.Collections)
                {
                    collections.RaiseChanged();
                }

                if (commit.SavedSearches)
                {
                    savedSearches.RaiseChanged();
                }

                if (commit.Report)
                {
                    importReport.RaiseChanged();
                }

                try
                {
                    await embeddings.AnnounceAsync(commit.Embeddings).ConfigureAwait(false);
                }
                catch (ObjectDisposedException)
                {
                    // The library closed after the commit: the vector index loads everything when it opens again.
                }
            },
            loggerFactory.CreateLogger<LibraryPackageMerger>());
    }

    /// <inheritdoc />
    public LibraryLayout Layout { get; }

    /// <inheritdoc />
    public Library Library { get; }

    /// <inheritdoc />
    public IFolderRepository Folders { get; }

    /// <inheritdoc />
    public IMediaItemRepository Items { get; }

    /// <inheritdoc />
    public IItemMetadataRepository Metadata { get; }

    /// <inheritdoc />
    public IMetadataHistoryRepository MetadataHistory { get; }

    /// <inheritdoc />
    public ICustomFieldRepository CustomFields { get; }

    /// <inheritdoc />
    public ITagRuleRepository TagRules { get; }

    /// <inheritdoc />
    public ITagRepository Tags { get; }

    /// <inheritdoc />
    public ITagOperationRepository TagOperations { get; }

    /// <inheritdoc />
    public IModelRegistrationRepository Models { get; }

    /// <inheritdoc />
    public IJobRepository Jobs { get; }

    /// <inheritdoc />
    public IKeyframeRepository Keyframes { get; }

    /// <inheritdoc />
    public IAnalyzerStateRepository AnalyzerStates { get; }

    /// <inheritdoc />
    public IActivityRepository Activity { get; }

    /// <inheritdoc />
    public IDuplicateGroupRepository Duplicates { get; }

    /// <inheritdoc />
    public IDuplicateResolutionRepository DuplicateResolutions { get; }

    /// <inheritdoc />
    public ICollectionRepository Collections { get; }

    /// <inheritdoc />
    public ISavedSearchRepository SavedSearches { get; }

    /// <inheritdoc />
    public ITranscriptRepository Transcripts { get; }

    /// <inheritdoc />
    public ISearchHistoryRepository SearchHistory { get; }

    /// <inheritdoc />
    public IVisualDuplicateRepository VisualDuplicates { get; }

    /// <inheritdoc />
    public IItemPairRepository Pairs { get; }

    /// <inheritdoc />
    public Abstractions.Sidecars.ISidecarChangeReader SidecarChanges { get; }

    /// <inheritdoc />
    public IReviewQueue ReviewQueue { get; }

    /// <inheritdoc />
    public ILibraryPackageWriter PackageWriter { get; }

    /// <inheritdoc />
    public ILibraryPackageMerger PackageMerger { get; }

    /// <inheritdoc />
    public IPackageImportReportStore ImportReport { get; }

    /// <inheritdoc />
    public IEmbeddingRepository Embeddings { get; }

    /// <inheritdoc />
    public ISearchStore Search { get; }

    /// <inheritdoc />
    public ILibraryMaintenance Maintenance => maintenance;

    /// <summary>
    /// Starts the writer of a library whose lock is held and whose schema is current.
    /// </summary>
    /// <param name="layout">The library's paths.</param>
    /// <param name="library">The library record.</param>
    /// <param name="connections">Connection factory of the library.</param>
    /// <param name="heldLock">The library's lock, which the open library now owns.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="loggerFactory">Creates the repositories' loggers.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The open library.</returns>
    public static async Task<OpenLibrary> StartAsync(
        LibraryLayout layout,
        Library library,
        LibraryConnectionFactory connections,
        LibraryLock heldLock,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var writer = await LibraryWriter.StartAsync(connections, cancellationToken).ConfigureAwait(false);
        return new OpenLibrary(layout, library, connections, writer, heldLock, timeProvider, loggerFactory);
    }

    /// <inheritdoc />
    public Task UpdateLibraryAsync(Library library, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(library);
        return writer.ExecuteAsync(
            async (db, token) =>
            {
                db.Libraries.Update(library);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task UpdateSettingsAsync(Func<LibrarySettings, LibrarySettings> change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);

        // The settings live in one shared record: reading them, changing them and writing them back has to be one step,
        // or two changes that start together would each overwrite the other (MFC-998).
        await settingsGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var previous = Library.Settings;
            Library.ChangeSettings(change(previous), timeProvider.GetUtcNow());
            try
            {
                await UpdateLibraryAsync(Library, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Keep what the library file still holds.
                Library.ChangeSettings(previous, timeProvider.GetUtcNow());
                throw;
            }
        }
        finally
        {
            settingsGate.Release();
        }
    }

    /// <summary>
    /// Waits for the queued writes, closes every connection, which checkpoints the WAL into the database file, and
    /// releases the lock.
    /// </summary>
    /// <returns>A task that completes when the library is closed.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 1)
        {
            return;
        }

        try
        {
            await maintenance.StopBackupsAsync().ConfigureAwait(false);
            await writer.DisposeAsync().ConfigureAwait(false);
            connections.Close();
        }
        finally
        {
            // Also when something above fails, or the library couldn't be opened again until the app restarts.
            heldLock.Dispose();
        }
    }
}
