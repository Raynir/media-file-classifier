using System.Text.Json;
using System.Text.Json.Serialization;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.DataAccess.Libraries;

/// <summary>
/// Swaps the data of a closed library with data that lies ready in its backups folder (E02-S09-T02). Files are only
/// renamed, on one volume. A journal is written first, so a swap the app didn't survive is turned back, or finished, when
/// the library is opened next: <see cref="RecoverAsync"/>. The caller holds the library's lock.
/// <para>
/// A place is a name in the backups folder: a folder with the library's files, or a <c>library-….db</c> file, which holds
/// the database and its side files only.
/// </para>
/// </summary>
/// <param name="layout">The library.</param>
/// <param name="logger">Logger.</param>
internal sealed partial class LibraryReplacement(LibraryLayout layout, ILogger logger)
{
    /// <summary>
    /// Name of the journal in the backups folder. It exists only while files are swapped.
    /// </summary>
    public const string JournalFileName = LibraryLayout.RestoreJournalFileName;

    /// <summary>
    /// Name of the journal while it's written.
    /// </summary>
    public const string JournalTemporaryFileName = JournalFileName + ".tmp";

    private const int MoveAttempts = 5;
    private static readonly TimeSpan MoveRetryDelay = TimeSpan.FromMilliseconds(100);

    // The -shm file only caches the WAL; SQLite rebuilds it.
    private static readonly string[] DatabaseParts =
        [LibraryLayout.DatabaseFileName, LibraryLayout.DatabaseFileName + "-wal", LibraryLayout.DatabaseFileName + "-journal"];

    private static readonly string[] PictureParts = [LibraryLayout.CoversFolderName, LibraryLayout.SearchImagesFolderName];

    /// <summary>
    /// Gets what runs before each change to the files, once the journal is written. Tests stop the swap there.
    /// </summary>
    internal Action? BeforeStep { get; init; }

    private string JournalPath => Path.Combine(layout.BackupsDirectory, JournalFileName);

    /// <summary>
    /// Checks whether a swap of this library was cut short.
    /// </summary>
    /// <param name="layout">The library.</param>
    /// <returns><c>true</c> if <see cref="RecoverAsync"/> has work to do.</returns>
    public static bool IsPending(LibraryLayout layout) => File.Exists(Path.Combine(layout.BackupsDirectory, JournalFileName));

    /// <summary>
    /// Gets where the library's database is right now, also in the middle of a swap: the one <see cref="RecoverAsync"/>
    /// puts in place, even while the other one is there.
    /// </summary>
    /// <param name="layout">The library.</param>
    /// <returns>The path; the usual one when it can't be told.</returns>
    public static string FindDatabase(LibraryLayout layout)
    {
        if (IsPending(layout) && TryRead(layout) is { } journal)
        {
            var kept = PathOf(layout, journal.Keep, LibraryLayout.DatabaseFileName);
            var source = PathOf(layout, journal.Source, LibraryLayout.DatabaseFileName);
            if (journal.FinishAfterCrash)
            {
                return File.Exists(source) ? source
                    : File.Exists(layout.DatabasePath) || !File.Exists(kept) ? layout.DatabasePath
                    : kept;
            }

            return File.Exists(kept) ? kept : layout.DatabasePath;
        }

        return layout.DatabasePath;
    }

    /// <summary>
    /// Moves the library's data to one place and the data from another into the library. When a step fails, everything goes
    /// back; if even that fails, the journal stays for the next open.
    /// </summary>
    /// <param name="source">Where the new data is.</param>
    /// <param name="keep">Where the present data goes.</param>
    /// <param name="withPictures">Whether covers and search pictures are swapped too.</param>
    /// <param name="finishAfterCrash">Whether a swap cut short is finished later, not turned back.</param>
    /// <returns>A task that completes when the files are swapped.</returns>
    public async Task SwapAsync(string source, string keep, bool withPictures, bool finishAfterCrash = false)
    {
        if (IsPending(layout))
        {
            // Its journal says where the library's files are. Only the next open may end it.
            throw new IOException($"{JournalPath} is from a replacement that hasn't ended.");
        }

        var parts = (withPictures ? DatabaseParts.Concat(PictureParts) : DatabaseParts)
            .Select(name => new SwapPart(name, HadLive: Exists(LivePath(name)), HasSource: Exists(PathOf(layout, source, name))))
            .ToList();
        if (!parts[0].HasSource)
        {
            throw new FileNotFoundException("The database to put in place is gone.", PathOf(layout, source, LibraryLayout.DatabaseFileName));
        }

        if (!parts[0].HadLive)
        {
            throw new FileNotFoundException("The library has no database.", layout.DatabasePath);
        }

        if (parts.Find(part => Exists(PathOf(layout, keep, part.Name))) is { } taken)
        {
            throw new IOException($"{PathOf(layout, keep, taken.Name)} already exists.");
        }

        if (!IsDatabaseFile(keep))
        {
            Directory.CreateDirectory(Path.Combine(layout.BackupsDirectory, keep));
        }

        var journal = new SwapJournal(SwapJournal.CurrentVersion, source, keep, finishAfterCrash, parts);
        Write(journal);
        try
        {
            File.Delete(layout.DatabasePath + "-shm");
            await ForwardAsync(journal).ConfigureAwait(false);
            await DeleteJournalAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            try
            {
                await BackwardAsync(journal).ConfigureAwait(false);
                await DeleteJournalAsync().ConfigureAwait(false);
            }
            catch (Exception undo) when (undo is IOException or UnauthorizedAccessException)
            {
                LogNotTurnedBack(undo, layout.RootDirectory);
            }

            throw;
        }
    }

    /// <summary>
    /// Ends a swap that was cut short.
    /// </summary>
    /// <returns>A task that completes when the library's files are in place.</returns>
    /// <exception cref="LibraryOpenException">The files can't be moved now. The journal stays.</exception>
    public async Task RecoverAsync()
    {
        if (!IsPending(layout))
        {
            return;
        }

        try
        {
            if (Read(layout) is not { } journal)
            {
                // Written whole before the first move, so an unreadable one isn't from a swap that moved anything.
                LogJournalUnreadable(JournalPath);
                if (!File.Exists(layout.DatabasePath))
                {
                    throw new IOException($"{JournalPath} can't be read, and the library has no database.");
                }
            }
            else
            {
                File.Delete(layout.DatabasePath + "-shm");
                var finish = journal.FinishAfterCrash;
                if (finish && IsSourceGone(journal))
                {
                    // Finishing would leave the library without a database, at every open.
                    LogSourceGone(PathOf(layout, journal.Source, LibraryLayout.DatabaseFileName), layout.RootDirectory);
                    finish = false;
                }

                if (finish)
                {
                    await ForwardAsync(journal).ConfigureAwait(false);
                }
                else if (!journal.FinishAfterCrash || !File.Exists(layout.DatabasePath))
                {
                    await BackwardAsync(journal).ConfigureAwait(false);
                    if (journal.FinishAfterCrash && !File.Exists(layout.DatabasePath))
                    {
                        throw new FileNotFoundException("The library has no database.", layout.DatabasePath);
                    }
                }

                LogRecovered(layout.RootDirectory, finish ? "finished" : "turned back");
            }

            await DeleteJournalAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new LibraryOpenException(LibraryOpenError.NotWritable, layout.RootDirectory, exception);
        }
    }

    /// <summary>
    /// Gets the path of a part in a place.
    /// </summary>
    /// <param name="layout">The library.</param>
    /// <param name="place">The place.</param>
    /// <param name="part">The part's name in the library folder.</param>
    /// <returns>The path.</returns>
    internal static string PathOf(LibraryLayout layout, string place, string part) => IsDatabaseFile(place)
        ? Path.Combine(layout.BackupsDirectory, place + part[LibraryLayout.DatabaseFileName.Length..])
        : Path.Combine(layout.BackupsDirectory, place, part);

    private static bool IsDatabaseFile(string place) => place.EndsWith(".db", StringComparison.OrdinalIgnoreCase);

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    // The journal is a file in the library folder: only names the app gives are followed.
    private static bool IsPlace(string? name) => name is not null
        && Path.GetFileName(name) == name
        && (LibraryLayout.IsRestoringFolderName(name)
            || LibraryLayout.TryParseBeforeRestoreFolderName(name, out _)
            || (IsDatabaseFile(name) && LibraryLayout.IsBackupFileName(name)));

    private static SwapJournal? Read(LibraryLayout layout)
    {
        try
        {
            var journal = JsonSerializer.Deserialize(
                File.ReadAllBytes(Path.Combine(layout.BackupsDirectory, JournalFileName)),
                SwapJournalContext.Default.SwapJournal);
            return journal is { Version: SwapJournal.CurrentVersion, Parts: not null }
                && IsPlace(journal.Source)
                && IsPlace(journal.Keep)
                && journal.Parts.All(part => DatabaseParts.Contains(part.Name)
                    || (PictureParts.Contains(part.Name) && !IsDatabaseFile(journal.Source) && !IsDatabaseFile(journal.Keep)))
                ? journal
                : null;
        }
        catch (Exception exception) when (exception is JsonException or FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static SwapJournal? TryRead(LibraryLayout layout)
    {
        try
        {
            return Read(layout);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // A virus scanner can hold a file that was just written, which stops its folder from being renamed for a moment.
    internal static async Task MoveAsync(string from, string to)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (Directory.Exists(from))
                {
                    Directory.Move(from, to);
                }
                else
                {
                    File.Move(from, to);
                }

                return;
            }
            catch (Exception exception) when (attempt < MoveAttempts && exception is IOException or UnauthorizedAccessException && !Exists(to))
            {
                await Task.Delay(MoveRetryDelay, TimeProvider.System).ConfigureAwait(false);
            }
        }
    }

    private Task StepAsync(string from, string to)
    {
        BeforeStep?.Invoke();
        return MoveAsync(from, to);
    }

    private async Task DeleteJournalAsync()
    {
        BeforeStep?.Invoke();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Delete(JournalPath);
                return;
            }
            catch (Exception exception) when (attempt < MoveAttempts && exception is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(MoveRetryDelay, TimeProvider.System).ConfigureAwait(false);
            }
        }
    }

    private string LivePath(string part) => Path.Combine(layout.RootDirectory, part);

    private void Write(SwapJournal journal)
    {
        var temporary = Path.Combine(layout.BackupsDirectory, JournalTemporaryFileName);
        try
        {
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, journal, SwapJournalContext.Default.SwapJournal);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, JournalPath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            TryDeleteFile(temporary);
            throw;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The next swap writes over it.
        }
    }

    // Both directions skip what is done already, so they can start again from any point.
    private async Task ForwardAsync(SwapJournal journal)
    {
        foreach (var part in journal.Parts)
        {
            var live = LivePath(part.Name);
            var keep = PathOf(layout, journal.Keep, part.Name);
            var source = PathOf(layout, journal.Source, part.Name);
            if (part.HadLive && Exists(live) && !Exists(keep))
            {
                await StepAsync(live, keep).ConfigureAwait(false);
            }

            if (part.HasSource && Exists(source))
            {
                await StepAsync(source, live).ConfigureAwait(false);
            }
            else if (part.Name == LibraryLayout.DatabaseFileName && !Exists(live))
            {
                // Gone since the swap began. The library must not be left without one.
                throw new FileNotFoundException("The database to put in place is gone.", source);
            }
        }
    }

    // Not where it was, and not known to be in the library: then the database that was there would be in the other place.
    // A database in the library can be either one, if the other place was emptied, so nothing next to it may be moved.
    private bool IsSourceGone(SwapJournal journal) =>
        !Exists(PathOf(layout, journal.Source, LibraryLayout.DatabaseFileName))
        && !(Exists(layout.DatabasePath) && Exists(PathOf(layout, journal.Keep, LibraryLayout.DatabaseFileName)));

    private async Task BackwardAsync(SwapJournal journal)
    {
        foreach (var part in journal.Parts)
        {
            var live = LivePath(part.Name);
            var keep = PathOf(layout, journal.Keep, part.Name);
            var source = PathOf(layout, journal.Source, part.Name);
            var moved = part.HadLive ? Exists(keep) : part.HasSource && !Exists(source);
            if (!moved)
            {
                continue;
            }

            if (Exists(live) && !Exists(source))
            {
                await StepAsync(live, source).ConfigureAwait(false);
            }

            if (part.HadLive)
            {
                await StepAsync(keep, live).ConfigureAwait(false);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Couldn't put the files of library {Directory} back; the next open tries again")]
    private partial void LogNotTurnedBack(Exception exception, string directory);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Replacing the data of library {Directory} was cut short; it was {Outcome}")]
    private partial void LogRecovered(string directory, string outcome);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Path}, which was being put back into library {Directory}, is gone; the library keeps the files it has")]
    private partial void LogSourceGone(string path, string directory);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Path} can't be read and is ignored")]
    private partial void LogJournalUnreadable(string path);
}

/// <summary>
/// The journal of a swap.
/// </summary>
/// <param name="Version">The format of the journal.</param>
/// <param name="Source">Where the new data comes from.</param>
/// <param name="Keep">Where the replaced data goes.</param>
/// <param name="FinishAfterCrash">Whether to finish it after a crash, not turn it back.</param>
/// <param name="Parts">What is swapped, in order.</param>
internal sealed record SwapJournal(int Version, string Source, string Keep, bool FinishAfterCrash, IReadOnlyList<SwapPart> Parts)
{
    /// <summary>
    /// The version this app writes and reads.
    /// </summary>
    public const int CurrentVersion = 1;
}

/// <summary>
/// A file or folder of the library that is swapped.
/// </summary>
/// <param name="Name">Its name in the library folder.</param>
/// <param name="HadLive">Whether the library had it.</param>
/// <param name="HasSource">Whether the new data has it.</param>
internal sealed record SwapPart(string Name, bool HadLive, bool HasSource);

/// <summary>
/// JSON of <see cref="SwapJournal"/>.
/// </summary>
[JsonSerializable(typeof(SwapJournal))]
internal sealed partial class SwapJournalContext : JsonSerializerContext;
