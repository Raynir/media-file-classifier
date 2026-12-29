using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.DataAccess.LibraryBackups;
using MediaFileClassifier.Infrastructure.Jobs;
using MediaFileClassifier.Infrastructure.Libraries;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Import;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Libraries;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases;
using MediaFileClassifier.UseCases.Libraries.CreateLibraryBackup;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Libraries.OpenLibrary;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryBackups;

/// <summary>
/// An open library on disk with everything a restore uses. "Before" is the library when <see cref="BackUpAsync"/> is
/// called: 3 items and one cover. "After" is what <see cref="ChangeAsync"/> makes of it: 5 items and another cover.
/// </summary>
internal sealed class RestoreTestBed : IAsyncDisposable
{
    public const string Before = "3 items, cover aaaa";
    public const string After = "5 items, cover bbbb";

    // Built once per test process, because migrating a new library takes most of a test's time.
    private static readonly LibraryTemplate ArchiveTemplate = new(
        "Archive",
        async parent =>
        {
            await using (var archive = await LibraryTestBed.CreateStore(new ManualClock(LibraryTestBed.Start)).CreateAsync(parent, "Archive"))
            {
                var folder = IndexedFolder.Create(archive.Library.Id, @"E:\Archive", @"E:\Archive", LibraryTestBed.Start);
                await archive.Folders.AddAsync(folder);
                foreach (var number in Enumerable.Range(1, 2))
                {
                    await archive.Items.AddAsync(
                        MediaItem.Discover(folder.Id, RelativePath.From($"{number}.jpg"), MediaType.Image, 1000, LibraryTestBed.Start, LibraryTestBed.Start, (UInt128)number, LibraryTestBed.Start));
                }

                WriteCover("cccc", archive.Layout);
            }

            new LibraryConnectionFactory(Path.Combine(parent, "Archive.mfc", LibraryLayout.DatabaseFileName)).Close();
        });

    private readonly ServiceProvider services;
    private readonly JobSystem? jobs;

    private RestoreTestBed(LibraryTestBed bed, IStageHandler[] handlers)
    {
        Bed = bed;
        Backups = new LibraryBackupFiles(bed.Store, bed.Clock, new Logger<LibraryBackupFiles>(Logged));
        Files = new LibraryRestoreFiles(Backups, bed.Store, bed.Clock, new Logger<LibraryRestoreFiles>(Logged));
        if (handlers.Length > 0)
        {
            var values = new InMemorySettingsStore();
            jobs = new JobSystem(handlers, () => values, new ProcessingSettings(2), new JobProgressTracker(bed.Clock), bed.Clock, NullLogger<JobSystem>.Instance);
        }

        Session = new LibrarySession(jobs);
        var collection = new ServiceCollection()
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .AddSingleton<TimeProvider>(bed.Clock)
            .AddSingleton<ILibraryStore>(bed.Store)
            .AddSingleton<ILibrarySession>(Session)
            .AddSingleton<ILibraryBackupFiles>(Backups)
            .AddSingleton<ILibraryRestoreFiles>(Files)
            .AddSingleton<ISettingsService>(Settings)
            .AddSingleton<ILibraryLocations, LibraryLocations>()
            .AddSingleton<ILibraryDeleter, LibraryDeleter>()
            .AddSingleton<LibraryWorkRegistry>()
            .AddSingleton<MediaFileClassifier.UseCases.Libraries.BackUpLibrary.RunningBackups>()
            .AddSingleton<MediaFileClassifier.UseCases.Libraries.ScheduledBackups.RestoreChoice>()
            .AddTransient<MediaFileClassifier.UseCases.Libraries.ScheduledBackups.AutomaticBackupPruner>()
            .AddSingleton<PackageExports>()
            .AddSingleton<PackageImports>()
            .AddSingleton<LibrarySwitcher>()
            .AddSingleton<KeptLibraryCleanup>()
            .AddSingleton<LibraryRestorer>()
            .AddMediatR(config => config.RegisterServicesFromAssembly(typeof(UseCasesModule).Assembly))

            // Without the folder check, which needs the file system services.
            .AddTransient<IRequestHandler<OpenLibraryCommand, OpenLibraryResult>>(provider => new HookedOpen(
                this,
                new OpenLibraryCommandHandler(
                    bed.Store,
                    provider.GetRequiredService<LibrarySwitcher>(),
                    Settings,
                    bed.Clock,
                    NullLogger<OpenLibraryCommandHandler>.Instance,
                    cleanup: provider.GetRequiredService<KeptLibraryCleanup>())));
        if (jobs is not null)
        {
            collection.AddSingleton<IJobSystem>(jobs);
        }

        services = collection.BuildServiceProvider();
    }

    public LibraryTestBed Bed { get; }

    public LibraryBackupFiles Backups { get; }

    public LibraryRestoreFiles Files { get; }

    public LibrarySession Session { get; }

    public JobSystem Jobs => jobs!;

    public TemporaryFolder Temporary { get; } = new();

    public ImportTestSettings Settings { get; } = new();

    public LibraryLayout Layout { get; private set; } = null!;

    /// <summary>
    /// Gets or sets what happens when the library is about to open. It can throw.
    /// </summary>
    public Func<Task> BeforeOpen { get; set; } = () => Task.CompletedTask;

    /// <summary>
    /// Gets the errors the backup and restore files logged.
    /// </summary>
    public RecordingLoggerFactory Logged { get; } = new();

    public KeptLibraryCleanup Cleanup => services.GetRequiredService<KeptLibraryCleanup>();

    public PackageExports Exports => services.GetRequiredService<PackageExports>();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static async Task<RestoreTestBed> CreateAsync(params IStageHandler[] handlers)
    {
        var bed = await LibraryTestBed.CreateAsync();
        var restore = new RestoreTestBed(bed, handlers) { Layout = bed.Library.Layout };
        await restore.Session.SetCurrentAsync(bed.Library);
        await restore.AddItemsAsync(1, 3);
        WriteCover("aaaa", restore.Layout);
        return restore;
    }

    /// <summary>
    /// Makes a backup, then changes the library, so a restore has something to go back to.
    /// </summary>
    /// <param name="kind">A <c>.mfcbackup</c> file or one of the app's own copies.</param>
    /// <returns>The backup's path.</returns>
    public async Task<string> BackUpAsync(string kind = "mfcbackup")
    {
        string path;
        if (kind == "mfcbackup")
        {
            path = (await Backups.WriteAsync(Session.Current!, new LibraryBackupOptions(Temporary.Combine("backups"), false, false, []), null, Token)).Path;
        }
        else
        {
            Assert.True((await SendAsync(new CreateLibraryBackupCommand(), Token)).Succeeded);
            path = Assert.Single(Directory.GetFiles(Layout.BackupsDirectory, "library-v*.db"));
        }

        await ChangeAsync();
        return path;
    }

    /// <summary>
    /// Makes backups of a library named Archive, with two items and a cover, that the app doesn't know.
    /// </summary>
    /// <returns>A <c>.mfcbackup</c> file, and a copy of the database.</returns>
    public async Task<(string Backup, string Copy)> BackUpArchiveAsync()
    {
        var parent = Temporary.Combine("elsewhere");
        var copy = Temporary.Combine($"library-v{Library.CurrentSchemaVersion}-20260102-030405-006.db");
        await ArchiveTemplate.CopyToAsync(Path.Combine(parent, "Archive.mfc"));
        await using var archive = await Bed.Store.OpenAsync(Path.Combine(parent, "Archive.mfc"), Token);
        var backup = await Backups.WriteAsync(archive, new LibraryBackupOptions(Temporary.Combine("backups"), false, false, []), null, Token);
        await archive.Maintenance.BackupAsync(copy, Token);
        return (backup.Path, copy);
    }

    public async Task ChangeAsync()
    {
        await AddItemsAsync(4, 2);
        File.Delete(Path.Combine(Layout.CoversDirectory, CoverName("aaaa")));
        WriteCover("bbbb", Layout);
    }

    public async Task AddItemsAsync(int first, int count)
    {
        for (var number = first; number < first + count; number++)
        {
            await Session.Current!.Items.AddAsync(Bed.NewItem(number), Token);
        }
    }

    public Task<T> SendAsync<T>(IRequest<T> request, CancellationToken cancellationToken = default) =>
        services.GetRequiredService<ISender>().Send(request, cancellationToken);

    public Task<RestoreFromBackupResult> RestoreAsync(string path, Action<RestoreLibraryProgress>? onProgress = null) => RestoreUntilAsync(path, onProgress, Token);

    public Task<RestoreFromBackupResult> RestoreUntilAsync(string path, Action<RestoreLibraryProgress>? onProgress, CancellationToken cancellationToken) =>
        SendAsync(new RestoreLibraryFromBackupCommand(path, onProgress is null ? null : new Reporter(onProgress)), cancellationToken);

    /// <summary>
    /// Describes the open library, which must be sound.
    /// </summary>
    /// <returns><see cref="Before"/>, <see cref="After"/> or something else.</returns>
    public Task<string> DescribeAsync()
    {
        Assert.Equal(Layout.RootDirectory, Session.Current!.Layout.RootDirectory);
        return DescribeOpenAsync();
    }

    /// <inheritdoc cref="DescribeAsync" />
    public async Task<string> DescribeOpenAsync()
    {
        var library = Session.Current!;
        Assert.True((await library.Maintenance.CheckIntegrityAsync(Token)).IsOk);
        return Describe((await library.Items.GetPageAsync(0, 500, Token)).Count, library.Layout.CoversDirectory);
    }

    public static string DescribeKept(string database)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM media_item";
        return Describe(Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture), Path.Combine(Path.GetDirectoryName(database)!, "covers"));
    }

    public string[] BackupFolderNames() => Directory.Exists(Layout.BackupsDirectory)
        ? [.. Directory.GetFileSystemEntries(Layout.BackupsDirectory).Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal)]
        : [];

    public async ValueTask DisposeAsync()
    {
        await Session.DisposeAsync();
        await Cleanup.Running;
        await services.DisposeAsync();
        jobs?.Dispose();
        await Bed.DisposeAsync();
        Temporary.Dispose();
    }

    private static string CoverName(string letter) => string.Concat(Enumerable.Repeat(letter, 8)) + ".webp";

    private static string Describe(int items, string covers) =>
        $"{items} items, cover {string.Join('+', Directory.Exists(covers) ? Directory.GetFiles(covers).Select(path => Path.GetFileName(path)[..4]) : [])}";

    private static void WriteCover(string letter, LibraryLayout layout)
    {
        Directory.CreateDirectory(layout.CoversDirectory);
        File.WriteAllText(Path.Combine(layout.CoversDirectory, CoverName(letter)), letter);
    }

    // Not Progress<T>, which reports later and on another thread.
    internal sealed class Reporter(Action<RestoreLibraryProgress> report) : IProgress<RestoreLibraryProgress>
    {
        public void Report(RestoreLibraryProgress value) => report(value);
    }

    private sealed class HookedOpen(RestoreTestBed owner, OpenLibraryCommandHandler inner) : IRequestHandler<OpenLibraryCommand, OpenLibraryResult>
    {
        public async Task<OpenLibraryResult> Handle(OpenLibraryCommand request, CancellationToken cancellationToken)
        {
            await owner.BeforeOpen();
            return await inner.Handle(request, cancellationToken);
        }
    }
}
