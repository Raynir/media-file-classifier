using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Sidecars;
using MediaFileClassifier.UseCases.Libraries;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Sidecars;

/// <summary>
/// Writes the sidecars of one batch of items and counts the outcomes (E07-S10-T03).
/// </summary>
/// <param name="clock">Times the retries.</param>
/// <param name="logger">Logs the files that were skipped.</param>
/// <param name="writer">Writes a sidecar. Without one, as on a platform without sidecars, no folder can be reached.</param>
/// <param name="files">Tells whether a folder's drive is still there.</param>
/// <param name="retryDelay">How long to wait before trying a sidecar again that another program has open.</param>
public sealed partial class SidecarFolderWriter(
    TimeProvider clock,
    ILogger<SidecarFolderWriter> logger,
    ISidecarWriter? writer = null,
    IMediaFileSource? files = null,
    TimeSpan? retryDelay = null)
{
    /// <summary>
    /// How often a sidecar that is open in another program is tried.
    /// </summary>
    public const int MaxAttempts = 3;

    /// <summary>
    /// How long to wait between two attempts.
    /// </summary>
    public static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Tells whether the folder can be reached now.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> if it can.</returns>
    public async Task<bool> IsReachableAsync(IndexedFolder folder, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return writer is not null && files is not null && Path.IsPathFullyQualified(folder.PlatformHandle)
            && await files.IsAvailableAsync(folder.ToHandle(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the sidecars of changed items. Both files of a RAW+JPEG pair get the shown one's values (DNEW-560).
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="changed">The items, each with what changed.</param>
    /// <param name="tally">The counts so far.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The new counts, or null if the folder's drive went away or its sidecars were turned off: the batch has to be written again. So it has to with
    /// <see cref="SidecarTally.IsDiskFull"/>.</returns>
    public async Task<SidecarTally?> WriteAsync(
        IOpenLibrary library,
        IReadOnlyDictionary<Id<MediaItem>, SidecarNeed> changed,
        SidecarTally tally,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(changed);
        ArgumentNullException.ThrowIfNull(tally);

        var waiting = await PrepareAsync(library, changed, tally.Folder, cancellationToken).ConfigureAwait(false);
        for (var attempt = 1; waiting.Count > 0; attempt++)
        {
            var inUse = new List<Pending>();
            foreach (var file in waiting)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!library.Library.Settings.WritesSidecars(tally.Folder.Id))
                {
                    return null;
                }

                var result = await TryWriteAsync(file, cancellationToken).ConfigureAwait(false);
                if (result is null or SidecarWriteResult.MediaMissing && !await IsReachableAsync(tally.Folder, cancellationToken).ConfigureAwait(false))
                {
                    return null;
                }

                switch (result)
                {
                    case SidecarWriteResult.Written:
                        tally = tally with { Written = tally.Written + 1 };
                        break;
                    case SidecarWriteResult.AccessDenied:
                        LogReadOnly(file.Path);
                        tally = tally with { ReadOnly = tally.ReadOnly + 1 };
                        break;
                    case SidecarWriteResult.Damaged:
                        LogDamaged(file.Path);
                        tally = tally with { Damaged = tally.Damaged + 1 };
                        break;
                    case SidecarWriteResult.DiskFull:
                        // The others would fail too, so they wait with this one (DNEW-570).
                        LogDiskFull(tally.Folder.DisplayPath);
                        return tally with { IsDiskFull = true };
                    case SidecarWriteResult.InUse when attempt < MaxAttempts:
                        inUse.Add(file);
                        break;
                    case SidecarWriteResult.InUse:
                        LogInUse(file.Path);
                        tally = tally with { Failed = tally.Failed + 1 };
                        break;
                    case null:
                        tally = tally with { Failed = tally.Failed + 1 };
                        break;
                    case SidecarWriteResult.MediaMissing when !file.IsMissing:
                        // It may be back before a rescan notices, and then nothing else asks for its sidecar.
                        tally = tally with { Gone = tally.Gone + 1 };
                        break;
                    default:
                        // Unchanged, or a missing file: it's named again when it's back.
                        break;
                }
            }

            waiting = inUse;
            if (waiting.Count > 0)
            {
                await Task.Delay(retryDelay ?? DefaultRetryDelay, clock, cancellationToken).ConfigureAwait(false);
            }
        }

        return tally;
    }

    private static async Task<List<Pending>> PrepareAsync(
        IOpenLibrary library,
        IReadOnlyDictionary<Id<MediaItem>, SidecarNeed> changed,
        IndexedFolder folder,
        CancellationToken cancellationToken)
    {
        // The files to write, each with the item that holds its values.
        var shown = await library.Pairs.GetMainItemsAsync([.. changed.Keys], cancellationToken).ConfigureAwait(false);
        var sources = changed.Keys.ToDictionary(id => id, id => shown.GetValueOrDefault(id, id));
        foreach (var pair in await library.Pairs.GetPairsAsync([.. sources.Values.Distinct()], cancellationToken).ConfigureAwait(false))
        {
            sources[pair.ItemId] = pair.MainItemId;
        }

        var paths = (await library.Items.GetPathsAsync([.. sources.Keys], cancellationToken).ConfigureAwait(false))
            .Where(item => item.FolderId == folder.Id && item.Status != MediaItemStatus.Excluded).ToList();
        var metadata = await library.Metadata.GetManyAsync([.. paths.Select(item => sources[item.Id]).Distinct()], cancellationToken).ConfigureAwait(false);
        var needs = paths.ToDictionary(
            item => item.Id,
            item => (changed.GetValueOrDefault(item.Id) ?? SidecarNeed.Update).And(changed.GetValueOrDefault(sources[item.Id])));

        // The changes that may have missed the sidecar, of the item and of the one that holds its values.
        Id<MediaItem>[] unsure = [.. needs.Where(need => need.Value.ReadsHistory).SelectMany(need => new[] { need.Key, sources[need.Key] }).Distinct()];
        var past = unsure.Length > 0 && library.Library.Settings.GetSidecarFolder(folder.Id).Since is { } since
            ? await library.SidecarChanges.ReadKeysAsync(unsure, since, cancellationToken).ConfigureAwait(false)
            : new Dictionary<Id<MediaItem>, IReadOnlySet<MetadataKey>>();
        var pending = new List<Pending>();
        foreach (var item in paths)
        {
            if (!metadata.TryGetValue(sources[item.Id], out var values))
            {
                continue;
            }

            var need = needs[item.Id];
            var keys = need.ReadsHistory
                ? need.Keys.Union(past.GetValueOrDefault(item.Id) ?? need.Keys).Union(past.GetValueOrDefault(sources[item.Id]) ?? need.Keys).ToHashSet()
                : need.Keys;
            if (SidecarContent.Of(values, keys) is { } update)
            {
                pending.Add(new Pending(Path.Combine(folder.PlatformHandle, item.Path.Value.Replace('/', Path.DirectorySeparatorChar)), update, item.Status == MediaItemStatus.Missing));
            }
        }

        return pending;
    }

    // Null when it failed in a way the writer has no result for, such as an invalid path.
    private async Task<SidecarWriteResult?> TryWriteAsync(Pending file, CancellationToken cancellationToken)
    {
        try
        {
            return await writer!.WriteAsync(file.Path, file.Update, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or OutOfMemoryException))
        {
            LogFailed(exception, file.Path);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The sidecar of {Path} can't be written: the folder or the sidecar is read-only")]
    private partial void LogReadOnly(string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The sidecar of {Path} is damaged and was left as it is")]
    private partial void LogDamaged(string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The disk is full; the sidecars of {Folder} wait for the next run")]
    private partial void LogDiskFull(string folder);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The sidecar of {Path} stayed open in another program and wasn't written")]
    private partial void LogInUse(string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Writing the sidecar of {Path} failed")]
    private partial void LogFailed(Exception exception, string path);

    private sealed record Pending(string Path, SidecarUpdate Update, bool IsMissing);
}
