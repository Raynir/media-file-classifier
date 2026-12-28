using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.UseCases.Activity.RecordActivity;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Sidecars;

/// <summary>
/// Keeps the XMP sidecars of the open library up to date in the background (E07-S10-T03). It waits for a pause in the
/// changes, reads from the edit history what changed since each folder's stored position, writes those sidecars and
/// stores the new position. What isn't written when the library closes or a drive goes away is written later (DNEW-564).
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="settings">Tells when sidecars are turned on or off.</param>
/// <param name="writer">Writes the sidecars.</param>
/// <param name="sender">Records the activity.</param>
/// <param name="publisher">Tells the UI about the outcome.</param>
/// <param name="clock">Times the wait.</param>
/// <param name="logger">Logs failures.</param>
/// <param name="timing">When to write; <see cref="SidecarTiming.Default"/> if null.</param>
public sealed partial class SidecarSynchronizer(
    ILibrarySession session,
    ISettingsStore settings,
    SidecarFolderWriter writer,
    ISender sender,
    IPublisher publisher,
    TimeProvider clock,
    ILogger<SidecarSynchronizer> logger,
    SidecarTiming? timing = null) : IDisposable
{
    /// <summary>
    /// How many changes, or items, are handled before the position is stored.
    /// </summary>
    internal const int BatchSize = 500;

    private static readonly IReadOnlySet<MetadataKey> NoKeys = new HashSet<MetadataKey>();

    private readonly Lock gate = new();
    private readonly SidecarFolderWriter writer = writer;
    private readonly ISender sender = sender;
    private readonly IPublisher publisher = publisher;
    private readonly TimeProvider clock = clock;
    private readonly SidecarTiming wait = timing ?? SidecarTiming.Default;
    private Attached? attached;
    private int started;

    /// <summary>
    /// Starts to follow the open library.
    /// </summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) == 0)
        {
            session.CurrentChanged += OnCurrentChanged;
            settings.Changed += OnSettingChanged;
            Attach(session.Current);
        }
    }

    /// <summary>
    /// Looks for work after the usual wait, e.g. because a drive is back.
    /// </summary>
    public void Request() => Request([]);

    /// <summary>
    /// Has the sidecars of items updated after the usual wait. The edit history names most changed items by itself, but
    /// not those of later analyzers in an item's first analysis.
    /// </summary>
    /// <param name="itemIds">The changed items.</param>
    public void Request(IReadOnlyCollection<Id<MediaItem>> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        Attached? current;
        lock (gate)
        {
            current = attached;
        }

        current?.Request(itemIds);
    }

    /// <summary>
    /// Waits until nothing is running or waiting to run, for tests.
    /// </summary>
    /// <returns>A task that ends when it's idle.</returns>
    public async Task IdleAsync()
    {
        while (true)
        {
            Task? running;
            lock (gate)
            {
                running = attached?.Running;
            }

            if (running is null)
            {
                return;
            }

            await running.ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        session.CurrentChanged -= OnCurrentChanged;
        settings.Changed -= OnSettingChanged;
        Attach(null);
    }

    private void OnCurrentChanged(object? sender, EventArgs e) => Attach(session.Current);

    private void OnSettingChanged(object? sender, SettingChangedEventArgs e)
    {
        if (e.Setting.Key == KnownSettings.SidecarsEnabled.Key)
        {
            Request();
        }
    }

    private void Attach(IOpenLibrary? library)
    {
        Attached? old;
        Attached? current;
        lock (gate)
        {
            if (ReferenceEquals(attached?.Library, library))
            {
                return;
            }

            old = attached;
            attached = current = library is null ? null : new Attached(this, library);
        }

        old?.Dispose();
        current?.Start();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Updating the sidecars failed; the next change tries again")]
    private partial void LogRunFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "The edit history no longer has every change since the last sidecar update; all items of {Folder} are checked")]
    private partial void LogGap(string folder);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sidecars of {Folder}: {Written} written, {ReadOnly} read-only, {Damaged} damaged, {Failed} failed")]
    private partial void LogTally(string folder, int written, int readOnly, int damaged, int failed);

    /// <summary>
    /// The work for one open library.
    /// </summary>
    private sealed class Attached(SidecarSynchronizer owner, IOpenLibrary library) : IDisposable
    {
        private readonly CancellationTokenSource stopping = new();

        // How far each folder really is. The stored position can be behind it, see ISidecarChangeReader.GetResumePositionAsync.
        private readonly Dictionary<Id<IndexedFolder>, long> positions = [];

        // The folders whose skipped files were looked at again since the library was opened (DNEW-569).
        private readonly HashSet<Id<IndexedFolder>> retried = [];

        // The named items of folders that couldn't be reached or whose disk is full. Only the run uses it.
        private readonly Dictionary<Id<IndexedFolder>, HashSet<Id<MediaItem>>> waiting = [];
        private HashSet<Id<MediaItem>> named = [];
        private DateTimeOffset firstRequest;
        private DateTimeOffset lastRequest;
        private bool requested;
        private bool disposed;

        public IOpenLibrary Library => library;

        // Read and written under the owner's lock.
        public Task? Running { get; private set; }

        public void Start()
        {
            library.Metadata.Changed += OnMetadataChanged;
            Request([]);
        }

        public void Dispose()
        {
            library.Metadata.Changed -= OnMetadataChanged;
            lock (owner.gate)
            {
                disposed = true;
                stopping.Cancel();
                stopping.Dispose();
            }
        }

        // Raised on the writer's thread, so this only takes note of the request.
        public void Request(IReadOnlyCollection<Id<MediaItem>> itemIds)
        {
            lock (owner.gate)
            {
                if (disposed || !HasWork(library.Library.Settings))
                {
                    return;
                }

                named.UnionWith(itemIds);
                lastRequest = owner.clock.GetUtcNow();
                if (!requested)
                {
                    requested = true;
                    firstRequest = lastRequest;
                }

                if (Running is null)
                {
                    var token = stopping.Token;
                    Running = Task.Run(() => RunAsync(token), CancellationToken.None);
                }
            }
        }

        // Nothing to do as long as no folder gets sidecars, or got them until now.
        private static bool HasWork(LibrarySettings settings) =>
            settings.SidecarsEnabled || settings.SidecarFolders.Any(folder => folder.Mode == SidecarMode.On || folder.Position is not null);

        // For the next run, which starts with the next request.
        private void Keep(IReadOnlyCollection<Id<MediaItem>> items)
        {
            lock (owner.gate)
            {
                named.UnionWith(items);
            }
        }

        private void Wait(Id<IndexedFolder> folderId, IEnumerable<Id<MediaItem>> items)
        {
            if (!waiting.TryGetValue(folderId, out var known))
            {
                waiting[folderId] = known = [];
            }

            known.UnionWith(items);
        }

        private bool HasNamedItems()
        {
            lock (owner.gate)
            {
                return named.Count > 0;
            }
        }

        private void OnMetadataChanged(object? sender, EventArgs e) => Request([]);

        private async Task RunAsync(CancellationToken token)
        {
            while (true)
            {
                HashSet<Id<MediaItem>> items = [];
                try
                {
                    await WaitForPauseAsync(token).ConfigureAwait(false);
                    lock (owner.gate)
                    {
                        requested = false;
                        (items, named) = (named, items);
                    }

                    await SynchronizeAsync(items, token).ConfigureAwait(false);
                }
                catch (Exception exception) when ((exception is OperationCanceledException && token.IsCancellationRequested) || exception is ObjectDisposedException)
                {
                    // The library closed or another one opened. The history still has the changes.
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    owner.LogRunFailed(exception);
                    Keep(items);
                }

                lock (owner.gate)
                {
                    if (!requested || disposed)
                    {
                        Running = null;
                        return;
                    }
                }
            }
        }

        private async Task WaitForPauseAsync(CancellationToken token)
        {
            while (true)
            {
                TimeSpan left;
                lock (owner.gate)
                {
                    var now = owner.clock.GetUtcNow();
                    var quiet = lastRequest + owner.wait.Quiet - now;
                    var longest = firstRequest + owner.wait.Longest - now;
                    left = quiet < longest ? quiet : longest;
                }

                if (left <= TimeSpan.Zero)
                {
                    return;
                }

                await Task.Delay(left, owner.clock, token).ConfigureAwait(false);
            }
        }

        private async Task SynchronizeAsync(HashSet<Id<MediaItem>> items, CancellationToken token)
        {
            var folders = await library.Folders.GetAllAsync(token).ConfigureAwait(false);
            await ForgetAsync(folders, token).ConfigureAwait(false);

            foreach (var group in (await library.Items.GetPathsAsync([.. items], token).ConfigureAwait(false)).GroupBy(item => item.FolderId, item => item.Id))
            {
                Wait(group.Key, group);
            }

            var tallies = new List<SidecarTally>();
            foreach (var folder in folders.Where(folder => library.Library.Settings.WritesSidecars(folder.Id)))
            {
                // An offline folder keeps its position and goes on when it's back.
                if (folder.Status == FolderStatus.Offline || !await owner.writer.IsReachableAsync(folder, token).ConfigureAwait(false))
                {
                    continue;
                }

                var tally = await SynchronizeAsync(folder, token).ConfigureAwait(false);
                if (tally.Written > 0 || tally.HasProblems)
                {
                    tallies.Add(tally);
                }

                if (tally.ReadOnly + tally.Failed > 0)
                {
                    await StoreAsync(library.Library.Settings.GetSidecarFolder(folder.Id) with { HasSkipped = true }, token).ConfigureAwait(false);
                }
            }

            if (tallies.Count > 0)
            {
                await ReportAsync(tallies).ConfigureAwait(false);
            }
        }

        // Drops the progress of folders that get no sidecars, so turning them on again writes every item (DNEW-567), and
        // the entries of removed folders.
        private async Task ForgetAsync(IReadOnlyList<IndexedFolder> folders, CancellationToken token)
        {
            var existing = folders.Select(folder => folder.Id).ToHashSet();
            LibrarySettings Forget(LibrarySettings current)
            {
                var changed = current;
                foreach (var entry in current.SidecarFolders)
                {
                    if (!existing.Contains(entry.FolderId))
                    {
                        changed = changed.With(new SidecarFolder(entry.FolderId));
                    }
                    else if (!current.WritesSidecars(entry.FolderId) && entry.Position is not null)
                    {
                        changed = changed.With(new SidecarFolder(entry.FolderId, entry.Mode));
                    }
                }

                return changed;
            }

            var settings = library.Library.Settings;
            foreach (var folder in positions.Keys.Where(id => !settings.WritesSidecars(id)).ToList())
            {
                positions.Remove(folder);
                waiting.Remove(folder);
            }

            if (!ReferenceEquals(Forget(settings), settings))
            {
                await library.UpdateSettingsAsync(Forget, token).ConfigureAwait(false);
            }
        }

        private async Task<SidecarTally> SynchronizeAsync(IndexedFolder folder, CancellationToken token)
        {
            var tally = new SidecarTally(folder);
            var stored = library.Library.Settings.GetSidecarFolder(folder.Id);
            if (stored.Position is null)
            {
                // Turned on just now. Changes made from here on come after this position, also while the items are written.
                stored = stored with { Position = await library.SidecarChanges.GetLatestPositionAsync(token).ConfigureAwait(false), WritesAll = true };
                await StoreAsync(stored, token).ConfigureAwait(false);
            }

            if (retried.Add(folder.Id) && stored.HasSkipped)
            {
                stored = stored with { WritesAll = true, HasSkipped = false };
                await StoreAsync(stored, token).ConfigureAwait(false);
            }

            var resume = stored.Position.Value;
            var position = positions.GetValueOrDefault(folder.Id, resume);
            var writesAll = stored.WritesAll;
            while (true)
            {
                var changes = await library.SidecarChanges.ReadChangesAsync(folder.Id, position, BatchSize, token).ConfigureAwait(false);
                if (await owner.writer.WriteAsync(library, changes.Items, tally, token).ConfigureAwait(false) is not { } counted)
                {
                    return tally;
                }

                tally = counted;
                if (tally.IsDiskFull)
                {
                    return tally;
                }

                // Before a position is stored that no longer covers them.
                foreach (var batch in waiting.GetValueOrDefault(folder.Id, []).Except(changes.Items.Keys).Chunk(BatchSize))
                {
                    if (await WriteItemsAsync(batch, tally, token).ConfigureAwait(false) is not { } sum)
                    {
                        return tally;
                    }

                    tally = sum;
                    if (tally.IsDiskFull)
                    {
                        return tally;
                    }
                }

                waiting.Remove(folder.Id);
                position = changes.Position;
                positions[folder.Id] = position;
                if (changes.HasGap && !writesAll)
                {
                    owner.LogGap(folder.DisplayPath);
                    writesAll = true;
                }

                // A job can finish while this runs. Its last items were named before that, and until they are written a
                // restart has to find them in the history.
                var safe = await library.SidecarChanges.GetResumePositionAsync(resume, position, token).ConfigureAwait(false);
                if (!HasNamedItems())
                {
                    resume = safe;
                }

                if (resume != stored.Position || writesAll != stored.WritesAll)
                {
                    stored = stored with { Position = resume, WritesAll = writesAll };
                    await StoreAsync(stored, token).ConfigureAwait(false);
                }

                if (changes.IsLast)
                {
                    break;
                }
            }

            return writesAll ? await WriteAllAsync(folder, tally, token).ConfigureAwait(false) : tally;
        }

        private async Task<SidecarTally> WriteAllAsync(IndexedFolder folder, SidecarTally tally, CancellationToken token)
        {
            Id<MediaItem>? last = null;
            while (true)
            {
                // Turned off meanwhile: the files written so far stay.
                if (!library.Library.Settings.WritesSidecars(folder.Id))
                {
                    return tally;
                }

                var page = await library.SidecarChanges.ListItemsAsync(folder.Id, last, BatchSize, token).ConfigureAwait(false);
                if (page.Count == 0)
                {
                    break;
                }

                if (await WriteItemsAsync(page, tally, token).ConfigureAwait(false) is not { } counted)
                {
                    return tally;
                }

                tally = counted;
                if (tally.IsDiskFull)
                {
                    return tally;
                }

                last = page[^1];
            }

            await library.UpdateSettingsAsync(
                current => current.With(current.GetSidecarFolder(folder.Id) with { WritesAll = false }), token).ConfigureAwait(false);
            return tally;
        }

        private Task<SidecarTally?> WriteItemsAsync(IEnumerable<Id<MediaItem>> items, SidecarTally tally, CancellationToken token) =>
            owner.writer.WriteAsync(library, items.ToDictionary(id => id, _ => NoKeys), tally, token);

        // Only the progress: the user may have changed the mode meanwhile.
        private Task StoreAsync(SidecarFolder progress, CancellationToken token) =>
            library.UpdateSettingsAsync(
                current => current.With(current.GetSidecarFolder(progress.FolderId) with { Position = progress.Position, WritesAll = progress.WritesAll, HasSkipped = progress.HasSkipped }), token);

        private async Task ReportAsync(List<SidecarTally> tallies)
        {
            foreach (var tally in tallies)
            {
                owner.LogTally(tally.Folder.DisplayPath, tally.Written, tally.ReadOnly, tally.Damaged, tally.Failed);
            }

            var written = tallies.Sum(tally => tally.Written);
            var problems = tallies.Exists(tally => tally.HasProblems);

            // Like an edit, a single sidecar without a problem isn't worth an entry.
            if (written > 1 || problems)
            {
                var counts = new Dictionary<string, long>
                {
                    [ActivityCounts.SidecarsWritten] = written,
                    [ActivityCounts.SidecarsReadOnly] = tallies.Sum(tally => tally.ReadOnly),
                    [ActivityCounts.SidecarsDamaged] = tallies.Sum(tally => tally.Damaged),

                    // A full disk stops at the first file.
                    [ActivityCounts.Failed] = tallies.Sum(tally => tally.Failed + (tally.IsDiskFull ? 1 : 0)),
                };
                await owner.sender.Send(
                    new RecordActivityCommand(
                        ActivityEventType.Sidecars,
                        problems ? ActivitySeverity.Warning : ActivitySeverity.Info,
                        Counts: counts.Where(count => count.Value > 0 || count.Key == ActivityCounts.SidecarsWritten).ToDictionary(),
                        FolderId: tallies is [var only] ? only.Folder.Id : null) { Library = library },
                    CancellationToken.None).ConfigureAwait(false);
            }

            await owner.publisher.Publish(new SidecarsSynchronized(library, tallies), CancellationToken.None).ConfigureAwait(false);
        }
    }
}
