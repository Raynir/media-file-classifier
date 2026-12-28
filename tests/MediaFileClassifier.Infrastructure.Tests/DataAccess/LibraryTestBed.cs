using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.Libraries;
using MediaFileClassifier.Testing.Libraries;
using MediaFileClassifier.Testing.Timing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// A real library in the temp folder, created by <see cref="LibraryStore"/>, with one folder and one model.
/// </summary>
internal sealed class LibraryTestBed : IAsyncDisposable
{
    /// <summary>
    /// The clock's start, whole milliseconds, because times are stored as Unix milliseconds.
    /// </summary>
    public static readonly DateTimeOffset Start = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);

    // One migrated, empty library per test process; each bed copies its files (D742).
    private static readonly LibraryTemplate Template = new(
        "test",
        async parent =>
        {
            var store = CreateStore(new ManualClock(Start));
            await using (await store.CreateAsync(parent, "test"))
            {
            }

            new LibraryConnectionFactory(Path.Combine(parent, "test.mfc", TemporaryLibrary.DatabaseFileName)).Close();
        });

    private LibraryTestBed(
        TemporaryLibrary temporary,
        ManualClock clock,
        LibraryStore store,
        IOpenLibrary library,
        IndexedFolder folder,
        ModelRegistration model)
    {
        Temporary = temporary;
        Clock = clock;
        Store = store;
        Library = library;
        Folder = folder;
        Model = model;
    }

    public TemporaryLibrary Temporary { get; }

    public LibraryStore Store { get; }

    public ManualClock Clock { get; }

    public IOpenLibrary Library { get; private set; }

    public IndexedFolder Folder { get; }

    public ModelRegistration Model { get; }

    /// <summary>
    /// Gets or sets a value indicating whether the end of the test checks that the edit history accounts for everything
    /// the items show. A test that writes metadata tables itself, past the repositories, switches it off.
    /// </summary>
    public bool ChecksHistory { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the test prunes the history, so that not every value is logged any more.
    /// What is logged must still be right.
    /// </summary>
    public bool PrunesHistory { get; set; }

    /// <summary>
    /// Creates a library named <c>test</c> with a folder and an embedding model.
    /// </summary>
    /// <param name="loggers">Creates the open library's loggers, or <c>null</c> for no logging.</param>
    /// <returns>The test bed. The caller disposes it.</returns>
    public static async Task<LibraryTestBed> CreateAsync(ILoggerFactory? loggers = null)
    {
        var temporary = TemporaryLibrary.Reserve();
        var clock = new ManualClock(Start);
        var store = CreateStore(clock, loggers);
        IOpenLibrary library;
        if (loggers is null)
        {
            // Created at Start with the name "test", so the copy is what CreateAsync would have made. Logging tests create from scratch.
            await Template.CopyToAsync(temporary.LibraryDirectory);
            library = await store.OpenAsync(temporary.LibraryDirectory, TestContext.Current.CancellationToken);
        }
        else
        {
            library = await store.CreateAsync(temporary.ParentDirectory, "test", TestContext.Current.CancellationToken);
        }

        var folder = IndexedFolder.Create(library.Library.Id, @"D:\Photos", @"D:\Photos", Start);
        await library.Folders.AddAsync(folder, TestContext.Current.CancellationToken);
        var model = ModelRegistration.Create("local", "clip", "1", null, 4, Start);
        await library.Models.AddAsync(model, TestContext.Current.CancellationToken);
        return new LibraryTestBed(temporary, clock, store, library, folder, model);
    }

    /// <summary>
    /// Creates a store with a fixed clock and no logging.
    /// </summary>
    /// <param name="clock">Clock.</param>
    /// <param name="loggers">Creates the open libraries' loggers, or <c>null</c> for no logging.</param>
    /// <returns>The store.</returns>
    public static LibraryStore CreateStore(TimeProvider clock, ILoggerFactory? loggers = null) =>
        new(clock, NullLogger<LibraryStore>.Instance, loggers ?? NullLoggerFactory.Instance);

    /// <summary>
    /// Makes a new, unsaved item in the test folder.
    /// </summary>
    /// <param name="number">Number used in the file name.</param>
    /// <returns>The item.</returns>
    public MediaItem NewItem(int number) =>
        MediaItem.Discover(
            Folder.Id,
            RelativePath.From($"album/IMG_{number:D5}.jpg"),
            MediaType.Image,
            1000 + number,
            Start.AddDays(-number),
            Start.AddDays(-number).AddHours(1),
            (UInt128)number * 7919,
            Start);

    /// <summary>
    /// Closes the library and opens it again.
    /// </summary>
    /// <returns>A task that completes when the library is open again.</returns>
    public async Task ReopenAsync()
    {
        await Library.DisposeAsync();
        await OpenAgainAsync();
    }

    /// <summary>
    /// Opens the library after it was closed.
    /// </summary>
    /// <returns>A task that completes when the library is open again.</returns>
    public async Task OpenAgainAsync() =>
        Library = await Store.OpenAsync(Temporary.LibraryDirectory, TestContext.Current.CancellationToken);

    /// <summary>
    /// Clears the pooled connections of this library's database file only, after a test opened it through a
    /// <see cref="LibraryConnectionFactory"/> of its own, so the next open starts from the file. Other tests' pools stay.
    /// </summary>
    public void ReleaseConnections() => new LibraryConnectionFactory(Temporary.DatabasePath).Close();

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await Library.DisposeAsync();
        IReadOnlyList<string> gaps = [];
        if (ChecksHistory && File.Exists(Temporary.DatabasePath))
        {
            gaps = await HistoryCheck.FindGapsAsync(Temporary.DatabasePath, PrunesHistory, CancellationToken.None);
        }

        // A test may have opened the file through a factory of its own; its pooled connection would keep the file locked.
        ReleaseConnections();
        Temporary.Dispose();
        Assert.True(gaps.Count == 0, "Metadata was written without the edit history (MFC-527), see MetadataChangeLog:\n" + string.Join('\n', gaps));
    }
}

/// <summary>
/// A logger that throws on the first message, to make a library operation fail once its database is written.
/// </summary>
/// <typeparam name="T">Category.</typeparam>
internal sealed class ThrowingLogger<T> : ILogger<T>
{
    /// <inheritdoc />
    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    /// <inheritdoc />
    public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Information;

    /// <inheritdoc />
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        throw new InvalidOperationException("Simulated failure.");
}

/// <summary>
/// Keeps the errors logged through it, with their exceptions.
/// </summary>
internal sealed class RecordingLoggerFactory : ILoggerFactory
{
    public List<(string Category, Exception? Exception)> Errors { get; } = [];

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    /// <inheritdoc />
    public void AddProvider(ILoggerProvider provider)
    {
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }

    private sealed class Logger(RecordingLoggerFactory owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
            {
                lock (owner.Errors)
                {
                    owner.Errors.Add((category, exception));
                }
            }
        }
    }
}
