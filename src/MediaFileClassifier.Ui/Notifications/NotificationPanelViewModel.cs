using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.UseCases.Common.Notifications;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Notifications;

/// <summary>
/// The notification panel (E15-S02-T02, D1345 to D1349): the open library's and the app's entries, newest first.
/// Opening it marks them as read, and what arrives while it is open too; the entries that were unread keep a mark
/// until it closes. Undo brings back everything removed since it opened. Use it on the UI thread.
/// </summary>
public sealed partial class NotificationPanelViewModel : ViewModelBase
{
    private readonly ObservableCollection<NotificationRowViewModel> rows = [];
    private readonly HashSet<Guid> marked = [];
    private readonly List<RemovedNotifications> removed = [];
    private readonly Dictionary<string, bool> fileExists = new(StringComparer.OrdinalIgnoreCase);
    private readonly INotificationHistory history;
    private readonly CommandRegistry commands;
    private readonly NotificationActionRunner actions;
    private readonly Localizer localizer;
    private readonly TimeProvider clock;
    private readonly IMediaFileSource? files;
    private readonly ILogger log;
    private bool clearedByClearAll;

    /// <summary>
    /// Initializes a new instance of the <see cref="NotificationPanelViewModel"/> class.
    /// </summary>
    /// <param name="history">The entries.</param>
    /// <param name="state">Whether the panel is open.</param>
    /// <param name="commands">Says which buttons work now.</param>
    /// <param name="actions">Runs the buttons.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="clock">Clock and time zone, for the times and day headers.</param>
    /// <param name="files">Says whether a button's file still exists, or <see langword="null"/> to not look.</param>
    /// <param name="logger">Logger, or <see langword="null"/> for none.</param>
    /// <param name="post">Runs an action on the UI thread, or <see langword="null"/> for the Avalonia dispatcher.</param>
    public NotificationPanelViewModel(
        INotificationHistory history,
        NotificationPanelState state,
        CommandRegistry commands,
        NotificationActionRunner actions,
        Localizer localizer,
        TimeProvider clock,
        IMediaFileSource? files = null,
        ILogger<NotificationPanelViewModel>? logger = null,
        Action<Action>? post = null)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(localizer);

        this.history = history;
        this.commands = commands;
        this.actions = actions;
        this.localizer = localizer;
        this.clock = clock;
        this.files = files;
        log = logger ?? NullLogger<NotificationPanelViewModel>.Instance;
        State = state;
        Rows = new ReadOnlyObservableCollection<NotificationRowViewModel>(rows);
        var toUi = post ?? (action => UiDispatch.Post(action));
        history.Changed += (_, _) => toUi(Refresh);
        localizer.Changed += (_, _) => Refresh();
        state.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NotificationPanelState.IsOpen))
            {
                OnOpenChanged();
            }
        };
        OnOpenChanged();
    }

    /// <summary>
    /// Gets whether the panel is open.
    /// </summary>
    public NotificationPanelState State { get; }

    /// <summary>
    /// Gets the entries, newest first. Empty while the panel is closed.
    /// </summary>
    public ReadOnlyObservableCollection<NotificationRowViewModel> Rows { get; }

    /// <summary>
    /// Gets the last look for the buttons' files, which tests wait for.
    /// </summary>
    internal Task FileCheck { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Gets a value indicating whether there is nothing to show.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsHint))]
    [NotifyCanExecuteChangedFor(nameof(ClearAllCommand))]
    public partial bool IsEmpty { get; private set; } = true;

    /// <summary>
    /// Gets the line that says what was removed, or <see langword="null"/> while nothing was.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRemovedText))]
    [NotifyPropertyChangedFor(nameof(ShowsHint))]
    public partial string? RemovedText { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the removed line, with Undo, shows.
    /// </summary>
    public bool HasRemovedText => RemovedText is not null;

    /// <summary>
    /// Gets a value indicating whether the empty panel explains what appears in it.
    /// </summary>
    public bool ShowsHint => IsEmpty && !HasRemovedText;

    /// <summary>
    /// Makes an entry the one Tab stops at.
    /// </summary>
    /// <param name="row">The entry.</param>
    public void SetCurrent(NotificationRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);

        foreach (var other in rows)
        {
            other.IsCurrent = other == row;
        }
    }

    private bool HasRows() => !IsEmpty;

    [RelayCommand(CanExecute = nameof(HasRows))]
    private void ClearAll()
    {
        clearedByClearAll = true;
        Removed(history.Clear());
    }

    [RelayCommand]
    private void Undo()
    {
        var all = removed.ToList();
        removed.Clear();
        clearedByClearAll = false;
        ShowRemoved();
        foreach (var one in all)
        {
            history.Restore(one);
        }
    }

    [RelayCommand]
    private void Close() => State.IsOpen = false;

    private void Remove(NotificationRowViewModel row) => Removed(history.Remove(row.Id));

    private void Removed(RemovedNotifications entries)
    {
        if (entries.Count > 0)
        {
            removed.Add(entries);
            ShowRemoved();
        }
    }

    private void ShowRemoved()
    {
        var count = removed.Sum(one => one.Count);
        RemovedText = count switch
        {
            0 => null,
            1 => localizer.Get(clearedByClearAll ? "Notifications_Cleared_One" : "Notifications_Removed"),
            _ => localizer.Format("Notifications_Cleared_Many", count),
        };
    }

    private void OnOpenChanged()
    {
        marked.Clear();
        removed.Clear();
        clearedByClearAll = false;
        fileExists.Clear();
        ShowRemoved();
        if (!State.IsOpen)
        {
            rows.Clear();
            IsEmpty = true;
            return;
        }

        Refresh();

        // What a second running copy changed meanwhile (D1396); it arrives as a change.
        _ = history.RefreshAsync();
    }

    private void Refresh()
    {
        if (!State.IsOpen)
        {
            return;
        }

        var unread = history.Entries.Where(entry => !entry.IsRead).Select(entry => entry.Id).ToList();
        if (unread.Count > 0)
        {
            marked.UnionWith(unread);
            history.MarkAllRead();
        }

        Show(history.Entries);
        FileCheck = Task.WhenAll(FileCheck, CheckFilesAsync());
    }

    // The rows are kept and moved rather than made again, so the focus stays where it is.
    private void Show(IReadOnlyList<NotificationEntry> entries)
    {
        var ids = entries.Select(entry => entry.Id).ToHashSet();
        for (var i = rows.Count - 1; i >= 0; i--)
        {
            if (!ids.Contains(rows[i].Id))
            {
                rows.RemoveAt(i);
            }
        }

        var today = DateOnly.FromDateTime(Local(clock.GetUtcNow()).DateTime);
        DateOnly? day = null;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var at = 0;
            while (at < rows.Count && rows[at].Id != entry.Id)
            {
                at++;
            }

            NotificationRowViewModel row;
            if (at == rows.Count)
            {
                row = new NotificationRowViewModel(entry, Remove);
                rows.Insert(i, row);
            }
            else
            {
                row = rows[at];
                if (at != i)
                {
                    rows.Move(at, i);
                }
            }

            var local = Local(entry.At);
            var date = DateOnly.FromDateTime(local.DateTime);
            var dayText = date == today ? localizer.Get("Activity_Today")
                : date == today.AddDays(-1) ? localizer.Get("Activity_Yesterday")
                : date.ToString("D", CultureInfo.CurrentCulture);
            row.DayHeader = date == day ? null : dayText;
            day = date;
            row.Time = local.DateTime.ToString("t", CultureInfo.CurrentCulture);
            row.FullTime = local.DateTime.ToString("F", CultureInfo.CurrentCulture);
            row.IsMarked = marked.Contains(entry.Id);
            row.AccessibleName = NameOf(row, dayText);
            ShowActions(row, entry);
        }

        IsEmpty = rows.Count == 0;
        if (rows.Count > 0 && !rows.Any(row => row.IsCurrent))
        {
            rows[0].IsCurrent = true;
        }
    }

    private DateTimeOffset Local(DateTimeOffset time) => TimeZoneInfo.ConvertTime(time, clock.LocalTimeZone);

    private string NameOf(NotificationRowViewModel row, string day)
    {
        var parts = new List<string>();
        if (row.IsMarked)
        {
            parts.Add(localizer.Get("Notifications_Name_Unread"));
        }

        parts.Add(localizer.Get(row.Severity switch
        {
            NotificationSeverity.Success => "Notifications_Name_Success",
            NotificationSeverity.Warning => "Notifications_Name_Warning",
            NotificationSeverity.Error => "Notifications_Name_Error",
            _ => "Notifications_Name_Information",
        }));
        parts.Add(row.Message.TrimEnd('.'));
        parts.Add($"{day}, {row.Time}");
        return string.Join(". ", parts) + ".";
    }

    private void ShowActions(NotificationRowViewModel row, NotificationEntry entry)
    {
        // A command that no longer exists has no button.
        var usable = entry.Actions
            .Where(action => action.Run is not null || action.FilePath is not null || commands.TryGet(action.CommandId, out _))
            .ToList();
        if (!row.Actions.Select(one => one.Action).SequenceEqual(usable))
        {
            row.Actions = [.. usable.Select(action => new NotificationRowActionViewModel(action, chosen => RunAsync(row.Id, chosen)))];
        }

        foreach (var one in row.Actions)
        {
            one.DisabledReason = WhyDisabled(one.Action);
        }
    }

    private string? WhyDisabled(NotificationAction action)
    {
        if (action.Run is not null)
        {
            return null;
        }

        if (action.FilePath is { } path)
        {
            return fileExists.TryGetValue(path, out var exists) && !exists ? localizer.Get("Notifications_FileMissing") : null;
        }

        if (!commands.TryGet(action.CommandId, out var command))
        {
            return null;
        }

        command.Refresh();
        return command.IsEnabled ? null : command.DisabledReason;
    }

    // Once per opening and per file, off the UI thread: a file on a network drive can take long to look for.
    private async Task CheckFilesAsync()
    {
        var unknown = rows.SelectMany(row => row.Actions)
            .Select(one => one.Action.FilePath)
            .OfType<string>()
            .Where(path => !fileExists.ContainsKey(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (files is null || unknown.Count == 0)
        {
            return;
        }

        foreach (var path in unknown)
        {
            // Claimed before the first await, so the next refresh doesn't look again.
            fileExists[path] = true;
        }

        foreach (var path in unknown)
        {
            var exists = await ExistsAsync(path);
            if (!State.IsOpen)
            {
                return;
            }

            fileExists[path] = exists;
            foreach (var one in rows.SelectMany(row => row.Actions).Where(one => one.Action.FilePath is not null))
            {
                one.DisabledReason = WhyDisabled(one.Action);
            }
        }
    }

    private async Task<bool> ExistsAsync(string path)
    {
        if (Path.GetDirectoryName(path) is not { Length: > 0 } folder)
        {
            return false;
        }

        try
        {
            var name = Path.GetFileName(path);
            var location = new FileLocation(new FolderHandle(folder, name), name);
            return await Task.Run(() => files!.GetStatAsync(location)) is not null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not OutOfMemoryException)
        {
            LogCheckFailed(log, exception);
            return false;
        }
    }

    private async Task RunAsync(Guid id, NotificationAction action)
    {
        // Before the action runs: it may close the app.
        history.MarkRead(id);
        State.IsOpen = false;
        await actions.RunAsync(action);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't look for the file of a notification")]
    private static partial void LogCheckFailed(ILogger logger, Exception exception);
}
