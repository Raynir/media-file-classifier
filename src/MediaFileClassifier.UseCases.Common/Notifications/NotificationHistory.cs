using System.Collections.Immutable;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Notifications;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.UseCases.Common.Notifications;

/// <summary>
/// Keeps the notification history (E15-S02-T01). Every change is a step made on the entries in memory at once and on the
/// stored ones in the background. A step that can't be saved is kept and made again with the next one, on whatever is
/// stored by then, so neither a full disk nor another running copy of the app loses entries.
/// </summary>
/// <param name="store">Stores the entries.</param>
/// <param name="session">Tells which library is open.</param>
/// <param name="clock">Tells the time.</param>
/// <param name="logger">Logger, or <see langword="null"/> for none.</param>
public sealed partial class NotificationHistory(
    INotificationHistoryStore store,
    ILibrarySession session,
    TimeProvider clock,
    ILogger<NotificationHistory>? logger = null) : INotificationHistory
{
    /// <summary>The most entries kept per library, and for the app (D1345).</summary>
    public const int MaxEntries = 200;

    /// <summary>How long an entry is kept (D1345).</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromDays(30);

    /// <summary>How long closing the app may wait for the last change to be saved.</summary>
    public static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(2);

    private readonly ILogger log = logger ?? NullLogger<NotificationHistory>.Instance;
    private readonly Lock gate = new();
    private readonly Dictionary<Guid, History> libraries = [];
    private readonly Dictionary<Guid, IReadOnlyList<NotificationAction>> actions = [];
    private readonly History app = new(null);
    private Task saving = Task.CompletedTask;
    private int started;

    private delegate ImmutableList<StoredNotification> Step(ImmutableList<StoredNotification> entries);

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public IReadOnlyList<NotificationEntry> Entries
    {
        get
        {
            lock (gate)
            {
                return [.. Shown()
                    .SelectMany(history => history.Entries.Select(entry => ToEntry(history, entry)))
                    .OrderByDescending(entry => entry.At)];
            }
        }
    }

    /// <inheritdoc />
    public int UnreadCount
    {
        get
        {
            lock (gate)
            {
                return Shown().Sum(history => history.Entries.Count(entry => !entry.IsRead));
            }
        }
    }

    /// <summary>
    /// Loads the history, follows the open library and removes old entries from every history, also those of libraries
    /// that aren't opened any more. Calling it again does nothing.
    /// </summary>
    /// <returns>A task that completes when the old entries are gone.</returns>
    public async Task StartAsync()
    {
        if (Interlocked.Exchange(ref started, 1) != 0)
        {
            return;
        }

        session.CurrentChanged += (_, _) => _ = RefreshAsync();
        await RefreshAsync().ConfigureAwait(false);
        try
        {
            foreach (var library in await store.ListLibrariesAsync().ConfigureAwait(false))
            {
                await store.UpdateAsync(library, entries => Prune([.. entries])).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogSaveFailed(log, exception);
        }
    }

    /// <inheritdoc />
    public Notification Add(Notification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var library = notification.IsAboutApp ? null : notification.Library ?? NotificationLibrary.From(session.Current);
        var buttons = new[] { notification.Action, notification.SecondAction }.OfType<NotificationAction>().ToList();
        var stored = new StoredNotification(
            Guid.CreateVersion7(),
            clock.GetUtcNow(),
            notification.Severity.ToString(),
            notification.Message,
            [.. buttons.Where(button => button.CanBeSaved).Select(button => new StoredNotificationButton(
                button.Label,
                button.CommandId.Length > 0 ? button.CommandId : null,
                button.FilePath))])
        {
            Key = notification.Key,
            IsRead = notification.IsSeen,
            LibraryDirectory = library?.Directory,
        };
        NotificationEntry entry;
        lock (gate)
        {
            var history = HistoryOf(library?.Id);
            actions[stored.Id] = buttons;

            // A save that is made again later must not replace what another running copy added after this one.
            var known = history.Entries.Select(other => other.Id).ToHashSet();
            Change(history, entries => entries.Exists(other => IsReplacedBy(other, stored) && other.At > stored.At && !known.Contains(other.Id))
                ? entries
                : entries.RemoveAll(other => IsReplacedBy(other, stored)).Insert(0, stored));
            entry = ToEntry(history, stored);
        }

        RaiseChanged();
        return notification with { Entry = entry };
    }

    /// <inheritdoc />
    public async Task<NotificationEntry?> FindAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await RefreshAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        lock (gate)
        {
            foreach (var history in libraries.Values.Append(app))
            {
                if (history.Entries.Find(entry => entry.Id == id) is { } entry)
                {
                    return ToEntry(history, entry);
                }
            }
        }

        foreach (var library in await store.ListLibrariesAsync(cancellationToken).ConfigureAwait(false))
        {
            var stored = await store.UpdateAsync(library, entries => entries, cancellationToken).ConfigureAwait(false);
            if (stored.Entries?.Any(entry => entry.Id == id) is true)
            {
                lock (gate)
                {
                    // Another running copy may have added it since this one last read the file. What this run changed
                    // and hasn't saved yet still counts.
                    var held = libraries.GetValueOrDefault(library.Value);
                    var entries = (held?.Pending ?? []).Aggregate(stored.Entries.ToImmutableList(), (all, step) => step(all));
                    return entries.Find(entry => entry.Id == id) is { } entry ? ToEntry(held ?? new History(library), entry) : null;
                }
            }
        }

        return null;
    }

    /// <inheritdoc />
    public void MarkRead(Guid id, NotificationLibrary? library = null)
    {
        HashSet<Guid> ids = [id];
        lock (gate)
        {
            if (library is not null)
            {
                HistoryOf(library.Id);
            }

            // An entry can be read before its history is loaded: a Windows notification opened its library.
            foreach (var history in Shown().Concat(libraries.Values).Distinct().ToList())
            {
                if (!history.IsLoaded || history.Entries.Exists(entry => entry.Id == id && !entry.IsRead))
                {
                    Change(history, entries => Replace(entries, ids, entry => entry with { IsRead = true }));
                }
            }
        }

        RaiseChanged();
    }

    /// <inheritdoc />
    public void MarkAllRead()
    {
        var any = false;
        lock (gate)
        {
            foreach (var history in Shown())
            {
                // Only the ones known here: what another running copy added meanwhile hasn't been seen.
                var ids = history.Entries.Where(entry => !entry.IsRead).Select(entry => entry.Id).ToHashSet();
                if (ids.Count > 0)
                {
                    any = true;
                    Change(history, entries => Replace(entries, ids, entry => entry with { IsRead = true }));
                }
            }
        }

        if (any)
        {
            RaiseChanged();
        }
    }

    /// <inheritdoc />
    public RemovedNotifications Remove(Guid id) => RemoveWhere(entry => entry.Id == id);

    /// <inheritdoc />
    public RemovedNotifications Clear() => RemoveWhere(_ => true);

    /// <inheritdoc />
    public void Restore(RemovedNotifications removed)
    {
        ArgumentNullException.ThrowIfNull(removed);
        lock (gate)
        {
            foreach (var group in removed.Entries.GroupBy(entry => entry.Library))
            {
                var entries = group.ToList();
                foreach (var (_, entry, buttons) in entries)
                {
                    if (buttons is not null)
                    {
                        actions[entry.Id] = buttons;
                    }
                }

                Change(HistoryOf(group.Key), current => entries.Aggregate(current, (all, one) => PutBack(all, one.Entry)));
            }
        }

        RaiseChanged();
    }

    /// <inheritdoc />
    public void Withdraw(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (gate)
        {
            // Only buttons of this run can stop applying: the saved ones all open the current state, so they stay.
            foreach (var entry in libraries.Values.Append(app).SelectMany(history => history.Entries).Where(entry => entry.Key == key))
            {
                if (actions.TryGetValue(entry.Id, out var buttons))
                {
                    actions[entry.Id] = buttons.Where(button => button.CanBeSaved).ToList();
                }
            }
        }

        RaiseChanged();
    }

    /// <inheritdoc />
    public Task RefreshAsync()
    {
        Task saved;
        lock (gate)
        {
            foreach (var history in Shown())
            {
                Save(history);
            }

            saved = saving;
        }

        RaiseChanged();
        return saved;
    }

    /// <inheritdoc />
    public Task ForgetLibraryAsync(Id<Library> library)
    {
        Task deleted;
        lock (gate)
        {
            if (libraries.Remove(library.Value, out var history))
            {
                foreach (var entry in history.Entries)
                {
                    actions.Remove(entry.Id);
                }

                history.Pending.Clear();
                history.IsForgotten = true;
            }

            deleted = saving = AfterAsync(saving, () => store.DeleteAsync(library));
        }

        RaiseChanged();
        return deleted;
    }

    /// <summary>
    /// Saves what is still waiting, when the app closes. It takes at most <see cref="FlushTimeout"/>.
    /// </summary>
    /// <returns>A task that completes when everything is saved, or the time is over.</returns>
    public async Task FlushAsync()
    {
        Task saved;
        lock (gate)
        {
            foreach (var history in libraries.Values.Append(app).Where(history => history.Pending.Count > 0))
            {
                Save(history);
            }

            saved = saving;
        }

        try
        {
            await saved.WaitAsync(FlushTimeout, clock).ConfigureAwait(false);
        }
        catch (TimeoutException exception)
        {
            LogSaveFailed(log, exception);
        }
    }

    private static bool IsReplacedBy(StoredNotification entry, StoredNotification newer) => newer.Key is not null && entry.Key == newer.Key;

    private static ImmutableList<StoredNotification> Replace(
        ImmutableList<StoredNotification> entries,
        HashSet<Guid> ids,
        Func<StoredNotification, StoredNotification> change) =>
        entries.ConvertAll(entry => ids.Contains(entry.Id) ? change(entry) : entry);

    private static ImmutableList<StoredNotification> PutBack(ImmutableList<StoredNotification> entries, StoredNotification entry)
    {
        if (entries.Exists(other => other.Id == entry.Id || IsReplacedBy(entry, other)))
        {
            return entries;
        }

        var place = entries.FindIndex(other => other.At <= entry.At);
        return entries.Insert(place < 0 ? entries.Count : place, entry);
    }

    private ImmutableList<StoredNotification> Prune(ImmutableList<StoredNotification> entries)
    {
        var oldest = clock.GetUtcNow() - KeptFor;
        var kept = entries.RemoveAll(entry => entry.At < oldest);
        return kept.Count > MaxEntries ? kept.GetRange(0, MaxEntries) : kept;
    }

    private NotificationEntry ToEntry(History history, StoredNotification entry) => new(
        entry.Id,
        history.Library is { } library ? new NotificationLibrary(library, entry.LibraryDirectory ?? string.Empty) : null,
        entry.At,
        Enum.TryParse<NotificationSeverity>(entry.Severity, out var severity) ? severity : NotificationSeverity.Info,
        entry.Message,
        entry.IsRead,
        actions.TryGetValue(entry.Id, out var buttons)
            ? buttons
            : [.. entry.Buttons.Select(button => new NotificationAction(button.Label, button.CommandId ?? string.Empty) { IsLasting = true, FilePath = button.FilePath })]);

    // Call under the gate, like everything below that isn't a task.
    private History HistoryOf(Id<Library>? library)
    {
        if (library is not { } id)
        {
            return app;
        }

        if (!libraries.TryGetValue(id.Value, out var history))
        {
            history = new History(id);
            libraries.Add(id.Value, history);
        }

        return history;
    }

    private IEnumerable<History> Shown()
    {
        yield return app;
        if (session.Current is { } open)
        {
            yield return HistoryOf(open.Library.Id);
        }
    }

    private void Change(History history, Step step)
    {
        history.Pending.Add(step);
        Update(history);
        Save(history);
    }

    private void Update(History history)
    {
        var entries = Prune(history.Pending.Aggregate(history.Stored, (all, step) => step(all)));
        var left = entries.Select(entry => entry.Id).ToHashSet();
        foreach (var gone in history.Entries.Where(entry => !left.Contains(entry.Id)))
        {
            actions.Remove(gone.Id);
        }

        history.Entries = entries;
    }

    private RemovedNotifications RemoveWhere(Func<StoredNotification, bool> isMeant)
    {
        List<Removed> removed = [];
        lock (gate)
        {
            foreach (var history in Shown())
            {
                var entries = history.Entries.Where(isMeant).ToList();
                if (entries.Count == 0)
                {
                    continue;
                }

                removed.AddRange(entries.Select(entry => new Removed(history.Library, entry, actions.GetValueOrDefault(entry.Id))));
                var ids = entries.Select(entry => entry.Id).ToHashSet();
                Change(history, all => all.RemoveAll(entry => ids.Contains(entry.Id)));
            }
        }

        if (removed.Count > 0)
        {
            RaiseChanged();
        }

        return new RemovedNotifications(removed);
    }

    private void Save(History history)
    {
        if (!history.IsQueued)
        {
            history.IsQueued = true;
            saving = AfterAsync(saving, () => SaveAsync(history));
        }
    }

    // One at a time, in order. A failure must not end the row.
    private async Task AfterAsync(Task before, Func<Task> work)
    {
        await before.ConfigureAwait(false);
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogSaveFailed(log, exception);
        }
    }

    private async Task SaveAsync(History history)
    {
        Step[] steps;
        lock (gate)
        {
            history.IsQueued = false;
            if (history.IsForgotten)
            {
                return;
            }

            steps = [.. history.Pending];
        }

        var stored = await store.UpdateAsync(
            history.Library,
            entries => Prune(steps.Aggregate(entries.ToImmutableList(), (all, step) => step(all)))).ConfigureAwait(false);
        lock (gate)
        {
            if (history.IsForgotten)
            {
                return;
            }

            if (stored.Entries is { } entries)
            {
                history.Stored = [.. entries];
                history.IsLoaded = true;
            }

            if (stored.IsSaved)
            {
                history.Pending.RemoveRange(0, steps.Length);
            }

            var before = history.Entries;
            Update(history);
            if (before.SequenceEqual(history.Entries))
            {
                return;
            }
        }

        RaiseChanged();
    }

    // One listener that fails must not stop the others, nor the sender of the notification.
    private void RaiseChanged()
    {
        foreach (var handler in Changed?.GetInvocationList() ?? [])
        {
            try
            {
                ((EventHandler)handler)(this, EventArgs.Empty);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                LogListenerFailed(log, exception);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A change of the notification history wasn't saved")]
    private static partial void LogSaveFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "A part of the app couldn't follow the notification history")]
    private static partial void LogListenerFailed(ILogger logger, Exception exception);

    /// <summary>
    /// A removed entry with its buttons of this run.
    /// </summary>
    internal sealed record Removed(Id<Library>? Library, StoredNotification Entry, IReadOnlyList<NotificationAction>? Actions);

    // One history: the app's or a library's.
    private sealed class History(Id<Library>? library)
    {
        public Id<Library>? Library { get; } = library;

        // What the store had last, without the pending steps.
        public ImmutableList<StoredNotification> Stored { get; set; } = [];

        // The steps not known to be saved, oldest first.
        public List<Step> Pending { get; } = [];

        // The stored entries with the pending steps made.
        public ImmutableList<StoredNotification> Entries { get; set; } = [];

        public bool IsLoaded { get; set; }

        public bool IsQueued { get; set; }

        public bool IsForgotten { get; set; }
    }
}
