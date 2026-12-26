#pragma warning disable RS0030 // wall-clock reads in test data or the real clock for the code under test, MFC-1137
using System.Collections.Concurrent;
using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Discovery;
using MediaFileClassifier.Infrastructure.Abstractions.Errors;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Hardware;
using MediaFileClassifier.Infrastructure.Abstractions.Hashing;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.AI;
using MediaFileClassifier.Infrastructure.AI.Imaging;
using MediaFileClassifier.Infrastructure.Capabilities;
using MediaFileClassifier.Infrastructure.Discovery;
using MediaFileClassifier.Infrastructure.Files;
using MediaFileClassifier.Infrastructure.Hashing;
using MediaFileClassifier.Infrastructure.Jobs;
using MediaFileClassifier.Infrastructure.Jobs.Errors;
using MediaFileClassifier.Infrastructure.Media;
using MediaFileClassifier.Infrastructure.Tests.AI.Embeddings;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Media.Thumbnails;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Hardware;
using MediaFileClassifier.Testing.Platform;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases;
using MediaFileClassifier.UseCases.Import;
using MediaFileClassifier.UseCases.Import.ImportFolders;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Import;

/// <summary>
/// A real library, a real folder on disk, and the import pipeline wired as the app wires it: discovery, hashing,
/// metadata, thumbnails and the job system (E03-S07).
/// </summary>
internal sealed class ImportTestBed : IAsyncDisposable
{
    private readonly ServiceProvider services;
    private TemporaryFolder? ownedRoot;

    private ImportTestBed(LibraryTestBed library, string root, IndexedFolder folder, ServiceProvider services, ImportTestSettings settings)
    {
        LibraryBed = library;
        Root = root;
        Folder = folder;
        this.services = services;
        Settings = settings;
    }

    public LibraryTestBed LibraryBed { get; }

    public IOpenLibrary Library => LibraryBed.Library;

    public string Root { get; }

    public IndexedFolder Folder { get; }

    public ImportTestSettings Settings { get; }

    /// <summary>
    /// Gets the setting values.
    /// </summary>
    public InMemorySettingsStore Store { get; private init; } = null!;

    /// <summary>
    /// Gets the processing setting definitions.
    /// </summary>
    public ProcessingSettings Processing { get; private init; } = null!;

    public IJobSystem Jobs => services.GetRequiredService<IJobSystem>();

    public ISender Sender => services.GetRequiredService<ISender>();

    public IServiceProvider Services => services;

    public RegisteredRecorder Registered => services.GetRequiredService<RegisteredRecorder>();

    public T Get<T>()
        where T : notnull => services.GetRequiredService<T>();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// Creates the bed. A given root folder is kept afterwards; otherwise a new temporary one is made and deleted.
    /// </summary>
    public static async Task<ImportTestBed> CreateAsync(int cpu = 2, string? root = null, Action<IServiceCollection>? configure = null)
    {
        var ownedRoot = root is null ? new TemporaryFolder() : null;
        root ??= ownedRoot!.Path;
        Directory.CreateDirectory(root);
        var library = await LibraryTestBed.CreateAsync();
        var folder = IndexedFolder.Create(library.Library.Library.Id, root, root, LibraryTestBed.Start);
        await library.Library.Folders.AddAsync(folder, Token);

        var settings = new ImportTestSettings();
        var processing = new ProcessingSettings(cpu);
        var capabilities = new CapabilityService([], NullLogger<CapabilityService>.Instance);
        if (ThumbnailTestSupport.HasFfmpeg)
        {
            capabilities.SetAvailable(KnownCapabilities.VideoAnalysis);
        }

        var collection = new ServiceCollection();
        configure?.Invoke(collection);

        // The analysis stage (E06-S01) is registered by AddUseCases; without providers it skips every analyzer.
        collection.TryAddSingleton<IAiProviderRegistry>(new AiProviderRegistry([], library.Clock));
        collection.TryAddSingleton<IAnalysisImageDecoder, SkiaAnalysisImageDecoder>();
        collection.TryAddSingleton<IModelStore>(new Siglip2StubStore(null));
        var analysisSettings = new InMemorySettingsStore { IsLibraryOpen = true };
        collection.TryAddSingleton<ISettingsStore>(analysisSettings);
        collection.TryAddSingleton(processing);
        collection.TryAddSingleton(TimeProvider.System);
        collection.TryAddSingleton<IFileHasher, XxHashFileHasher>();
        collection.TryAddSingleton<IFolderDiscovery, FolderDiscovery>();
        collection.TryAddEnumerable(ServiceDescriptor.Singleton<IExceptionClassifier, AiExceptionClassifier>());
        var services = collection
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .AddSingleton<ICapabilityService>(capabilities)
            .AddSingleton<ISettingsService>(settings)
            .AddSingleton<IHardwareInfo>(new FakeHardwareInfo(memoryBytes: 8L << 30))
            .AddSingleton<IMediaFileSource, FileSystemMediaFileSource>()
            .AddSingleton<IPerceptualHasher, SkiaPerceptualHasher>()
            .AddSingleton<IMediaHasher, MediaHasher>()
            .AddSingleton<ILibrarySession>(new BedSession(library))
            .AddSingleton<RegisteredRecorder>()
            .AddSingleton<INotificationHandler<MediaItemRegistered>>(provider => provider.GetRequiredService<RegisteredRecorder>())

            // Retries of transient failures (E05-S04) don't wait in tests.
            .AddSingleton(new RetryPolicy(5, TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(40)))
            .AddSingleton<IPowerStatus>(new FakePowerStatus())
            .AddSingleton<IFullScreenMonitor>(new FakeFullScreenMonitor())
            .AddSingleton<IUserActivityMonitor>(new FakeUserActivityMonitor(new ManualClock()))
            .AddJobs()
            .AddMedia()
            .AddUseCases()
            .BuildServiceProvider();
        var bed = new ImportTestBed(library, root, folder, services, settings) { ownedRoot = ownedRoot, Store = analysisSettings, Processing = processing };

        // Automatic analysis (E06-S06) would queue analysis jobs after every import; these tests only look at the import.
        await library.Library.UpdateSettingsAsync(current => current with { AnalyzeAutomatically = false }, Token);
        await bed.Jobs.StartAsync(library.Library, Token);
        return bed;
    }

    public string Copy(string source, string relativePath)
    {
        var target = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(source, target, overwrite: true);
        return target;
    }

    /// <summary>
    /// Writes copies of a JPEG that differ in their trailing bytes, which decoders ignore, so each has its own hashes.
    /// </summary>
    public void WriteDistinctPhotos(int count, string directory = "photos")
    {
        var photo = File.ReadAllBytes(Testing.Media.SampleMedia.JpegWithExif);
        Directory.CreateDirectory(Path.Combine(Root, directory));
        for (var i = 0; i < count; i++)
        {
            File.WriteAllBytes(Path.Combine(Root, directory, $"IMG_{i:D5}.jpg"), [.. photo, .. BitConverter.GetBytes(i)]);
        }
    }

    public async Task<Id<ProcessingJob>> ImportAsync()
    {
        var started = await Sender.Send(new ImportFoldersCommand([Folder.Id]), Token);
        return Assert.Single(started);
    }

    /// <summary>
    /// Waits until no work is pending. The wait fails when the pending count hasn't changed for <paramref name="stallTimeout"/>
    /// (a stuck queue; 60 s, times the CI multiplier, by default), so a slow machine running the whole solution's tests
    /// doesn't fail a queue that is still draining. Any change of the count is progress: an import starts with only its
    /// discovery pending, and the count then grows while discovery queues the files before it drains (MFC-1069).
    /// </summary>
    /// <param name="stallTimeout">How long the count may stay the same.</param>
    /// <returns>A task that completes when the queue is empty.</returns>
    public Task WaitUntilIdleAsync(TimeSpan? stallTimeout = null) =>
        TestWait.UntilAsync(
            token => Library.Jobs.CountPendingAsync(token),
            pending => pending == 0,
            pending => $"the import to finish: {pending} work items still pending",
            stallTimeout ?? TimeSpan.FromSeconds(60),
            restartOnChange: true);

    /// <summary>
    /// Waits until at least <paramref name="count"/> activity events of <paramref name="type"/> are recorded; the
    /// recorder writes them after the job's own work, on another thread.
    /// </summary>
    /// <param name="type">The event type.</param>
    /// <param name="count">How many.</param>
    /// <returns>The first page of events of that type.</returns>
    public async Task<IReadOnlyList<ActivityEvent>> WaitForActivityAsync(ActivityEventType type, int count = 1)
    {
        var filter = new ActivityFilter([type]);
        await TestWait.UntilAsync(
            token => Library.Activity.CountAsync(filter, token),
            recorded => recorded >= count,
            recorded => $"{count} {type} activity events; {recorded} recorded");
        return await Library.Activity.GetPageAsync(filter, 0, 50, TestContext.Current.CancellationToken);
    }

    public async Task<IReadOnlyList<MediaItem>> ItemsAsync() =>
        [.. (await Library.Items.GetPageAsync(0, 100_000, Token)).Where(item => item.FolderId == Folder.Id)];

    public async Task RestartAsync()
    {
        await Jobs.StopAsync();
        await LibraryBed.ReopenAsync();
        await Jobs.StartAsync(Library, Token);
    }

    public async ValueTask DisposeAsync()
    {
        await Jobs.StopAsync();
        await services.DisposeAsync();
        await LibraryBed.DisposeAsync();
        ownedRoot?.Dispose();
    }
}

/// <summary>
/// The bed's library as the open one, also after it's reopened.
/// </summary>
internal sealed class BedSession(LibraryTestBed library) : ILibrarySession
{
    public event EventHandler? CurrentChanged
    {
        add { }
        remove { }
    }

    public IOpenLibrary? Current => library.Library;

    public Task SetCurrentAsync(IOpenLibrary? library) => throw new NotSupportedException();
}

/// <summary>
/// Records the <see cref="MediaItemRegistered"/> notifications.
/// </summary>
internal sealed class RegisteredRecorder : INotificationHandler<MediaItemRegistered>
{
    public ConcurrentQueue<MediaItemRegistered> Received { get; } = new();

    public Task Handle(MediaItemRegistered notification, CancellationToken cancellationToken)
    {
        Received.Enqueue(notification);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Settings held in memory.
/// </summary>
internal sealed class ImportTestSettings : ISettingsService
{
    public AppSettings Current { get; set; } = new();

    public void Save(AppSettings settings) => Current = settings;

    public AppSettings Update(Func<AppSettings, AppSettings> change) => Current = change(Current);
}
