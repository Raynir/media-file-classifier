using System.Text.Json;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Notifications;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.Notifications;

/// <summary>
/// The notification history as JSON files in the app data folder's <c>notifications</c> folder (E15-S02-T01, D1346):
/// <c>app.json</c>, and one per library named after its ID. A lock file held during every read and write keeps two
/// running copies from losing each other's changes, and a file is replaced as a whole, so a crash leaves the old one.
/// </summary>
/// <param name="paths">Locates the app data folder.</param>
/// <param name="clock">Times the wait for the lock.</param>
/// <param name="logger">Logger. Each file's trouble is logged once, until it works again.</param>
public sealed partial class FileNotificationHistoryStore(IAppPaths paths, TimeProvider clock, ILogger<FileNotificationHistoryStore> logger)
    : INotificationHistoryStore
{
    /// <summary>The version of the format this app writes. A newer file is left as it is.</summary>
    internal const int FormatVersion = 1;

    /// <summary>The name of the app's own file.</summary>
    internal const string AppFileName = "app" + Extension;

    /// <summary>The name of the lock file.</summary>
    internal const string LockFileName = ".lock";

    /// <summary>What a damaged file's name ends with once it is set aside.</summary>
    internal const string DamagedSuffix = ".bad";

    /// <summary>How long to wait for another running copy to let go of the files.</summary>
    internal static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(1);

    private const string Extension = ".json";
    private static readonly TimeSpan LockRetry = TimeSpan.FromMilliseconds(20);

    private readonly string folder = Path.Combine(paths.DataDirectory, AppDataEntries.NotificationsFolderName);
    private readonly HashSet<string> troubled = [];

    /// <inheritdoc />
    public Task<StoredNotificationHistory> UpdateAsync(
        Id<Library>? library,
        Func<IReadOnlyList<StoredNotification>, IReadOnlyList<StoredNotification>> change,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        return Task.Run(() => UpdateCoreAsync(FileOf(library), change, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<Id<Library>>> ListLibrariesAsync(CancellationToken cancellationToken = default) => Task.Run<IReadOnlyList<Id<Library>>>(
        () =>
        {
            try
            {
                return Directory.Exists(folder)
                    ? [.. Directory.EnumerateFiles(folder, "*" + Extension)
                        .Select(file => Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "D", out var id) ? id : Guid.Empty)
                        .Where(id => id != Guid.Empty)
                        .Select(id => new Id<Library>(id))]
                    : [];
            }
            catch (Exception exception) when (IsFileTrouble(exception))
            {
                Report(folder, exception);
                return [];
            }
        },
        cancellationToken);

    /// <inheritdoc />
    public Task DeleteAsync(Id<Library> library, CancellationToken cancellationToken = default) => Task.Run(
        async () =>
        {
            var file = FileOf(library);
            try
            {
                if (!Directory.Exists(folder))
                {
                    return;
                }

                using var held = await LockAsync(cancellationToken).ConfigureAwait(false);
                File.Delete(file);
                File.Delete(file + DamagedSuffix);
                Forget(file);
            }
            catch (Exception exception) when (IsFileTrouble(exception))
            {
                Report(file, exception);
            }
        },
        cancellationToken);

    private static bool IsFileTrouble(Exception exception) => exception is IOException or UnauthorizedAccessException;

    private static void Write(string file, IReadOnlyList<StoredNotification> entries)
    {
        var temporary = file + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, new NotificationHistoryDocument(FormatVersion, entries), NotificationHistoryJson.Default.NotificationHistoryDocument);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, file, overwrite: true);
    }

    private string FileOf(Id<Library>? library) => Path.Combine(folder, library is { } id ? id.Value.ToString("D") + Extension : AppFileName);

    private async Task<StoredNotificationHistory> UpdateCoreAsync(
        string file,
        Func<IReadOnlyList<StoredNotification>, IReadOnlyList<StoredNotification>> change,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<StoredNotification>? stored = null;
        try
        {
            Directory.CreateDirectory(folder);
            using var held = await LockAsync(cancellationToken).ConfigureAwait(false);
            stored = Read(file);
            var changed = change(stored);
            if (changed.Count == 0)
            {
                File.Delete(file);
            }
            else if (!stored.SequenceEqual(changed))
            {
                Write(file, changed);
            }

            Forget(file);
            return new StoredNotificationHistory(changed, IsSaved: true);
        }
        catch (Exception exception) when (IsFileTrouble(exception))
        {
            Report(file, exception);
            return new StoredNotificationHistory(stored, IsSaved: false);
        }
    }

    private IReadOnlyList<StoredNotification> Read(string file)
    {
        byte[] content;
        try
        {
            content = File.ReadAllBytes(file);
        }
        catch (FileNotFoundException)
        {
            return [];
        }

        try
        {
            if (JsonSerializer.Deserialize(content, NotificationHistoryJson.Default.NotificationHistoryHeader)?.Version > FormatVersion)
            {
                throw new IOException("A newer version of the app wrote this notification history.");
            }

            var entries = JsonSerializer.Deserialize(content, NotificationHistoryJson.Default.NotificationHistoryDocument)?.Entries;
            return entries is not null && entries.All(entry => entry is not null && entry.Buttons.All(button => button is not null))
                ? entries
                : throw new JsonException("The notification history contains null.");
        }
        catch (JsonException exception)
        {
            // When it can't be set aside, that is an IOException: the file stays, and is tried again.
            var damaged = file + DamagedSuffix;
            File.Move(file, damaged, overwrite: true);
            LogDamaged(exception, file, damaged);
            return [];
        }
    }

    // The operating system lets go of the lock when a process ends, so a crash leaves none behind.
    private async Task<FileStream> LockAsync(CancellationToken cancellationToken)
    {
        var started = clock.GetTimestamp();
        while (true)
        {
            try
            {
                return new FileStream(Path.Combine(folder, LockFileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (clock.GetElapsedTime(started) < LockTimeout)
            {
                await Task.Delay(LockRetry, clock, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private void Forget(string file)
    {
        lock (troubled)
        {
            troubled.Remove(file);
        }
    }

    private void Report(string file, Exception exception)
    {
        lock (troubled)
        {
            if (!troubled.Add(file))
            {
                return;
            }
        }

        LogTrouble(exception, file);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The notification history {File} is damaged and starts empty; the damaged file was kept as {Damaged}")]
    private partial void LogDamaged(Exception exception, string file, string damaged);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The notification history {File} can't be read or saved now; it is tried again at the next change")]
    private partial void LogTrouble(Exception exception, string file);
}
