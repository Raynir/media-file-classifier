using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.History;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Settings;
using MediaFileClassifier.Ui.ViewModels.Import;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Metadata.History.GetItemHistory;
using MediaFileClassifier.UseCases.Metadata.History.Pruning;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Details;

/// <summary>
/// What the History tab shows.
/// </summary>
public enum HistoryTabState
{
    /// <summary>Nothing: no item, or a load that hasn't taken long enough for the skeleton.</summary>
    None,

    /// <summary>The skeleton.</summary>
    Loading,

    /// <summary>No changes yet.</summary>
    Empty,

    /// <summary>The history couldn't be read.</summary>
    Failed,

    /// <summary>The list of changes.</summary>
    Changes,
}

/// <summary>
/// The details panel's History tab (E07-S07, MFC-530): the focused item's changes, newest first, with a restore per
/// value. It reads only while it's the open tab.
/// </summary>
public sealed partial class HistoryTabViewModel : ViewModelBase
{
    private static readonly TimeSpan SkeletonDelay = TimeSpan.FromMilliseconds(200);

    private readonly ISender sender;
    private readonly Localizer localizer;
    private readonly HistoryTexts texts;
    private readonly INotificationService? notifications;
    private readonly SettingsWindowPresenter? settings;
    private readonly Settings.LibraryHistorySectionViewModel? historySettings;
    private readonly TimeProvider clock;
    private readonly ILogger logger;
    private Id<MediaItem>? itemId;
    private string? showingName;
    private bool isOpen;
    private bool isStale = true;
    private long? next;
    private int loads;
    private HistorySettings? retention;

    /// <summary>
    /// Initializes a new instance of the <see cref="HistoryTabViewModel"/> class.
    /// </summary>
    /// <param name="sender">Sends the use cases.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="notifications">Shows the toasts of a restore, or <see langword="null"/> for none.</param>
    /// <param name="settings">Opens the settings for the footer's link, or <see langword="null"/> for no link.</param>
    /// <param name="clock">The clock for the day headers and the skeleton.</param>
    /// <param name="logger">Logs a load or restore that failed.</param>
    /// <param name="historySettings">The settings section the footer's link scrolls to.</param>
    public HistoryTabViewModel(
        ISender sender,
        Localizer localizer,
        INotificationService? notifications = null,
        SettingsWindowPresenter? settings = null,
        TimeProvider? clock = null,
        ILogger<HistoryTabViewModel>? logger = null,
        Settings.LibraryHistorySectionViewModel? historySettings = null)
    {
        this.sender = sender;
        this.localizer = localizer;
        this.notifications = notifications;
        this.settings = settings;
        this.historySettings = historySettings;
        this.clock = clock ?? TimeProvider.System;
        this.logger = logger ?? NullLogger<HistoryTabViewModel>.Instance;
        texts = new HistoryTexts(localizer);
        localizer.Changed += (_, _) => Retext();
    }

    /// <summary>
    /// Gets the changes, newest first.
    /// </summary>
    public ObservableCollection<HistoryChangeViewModel> Changes { get; } = [];

    /// <summary>
    /// Gets what the tab shows.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoading), nameof(IsEmpty), nameof(IsFailed), nameof(HasChanges), nameof(HasFooter))]
    public partial HistoryTabState State { get; private set; }

    /// <summary>
    /// Gets or sets the change the list's keyboard focus is on.
    /// </summary>
    [ObservableProperty]
    public partial HistoryChangeViewModel? SelectedChange { get; set; }

    /// <summary>
    /// Gets the line that names the focused item while several are selected, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasShowing))]
    public partial string? Showing { get; private set; }

    /// <summary>
    /// Gets the line under the list: how long the history is kept.
    /// </summary>
    [ObservableProperty]
    public partial string Footer { get; private set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether the skeleton shows.
    /// </summary>
    public bool IsLoading => State == HistoryTabState.Loading;

    /// <summary>
    /// Gets a value indicating whether the empty state shows.
    /// </summary>
    public bool IsEmpty => State == HistoryTabState.Empty;

    /// <summary>
    /// Gets a value indicating whether the failure shows.
    /// </summary>
    public bool IsFailed => State == HistoryTabState.Failed;

    /// <summary>
    /// Gets a value indicating whether the list shows.
    /// </summary>
    public bool HasChanges => State == HistoryTabState.Changes;

    /// <summary>
    /// Gets a value indicating whether the footer shows.
    /// </summary>
    public bool HasFooter => State is HistoryTabState.Changes or HistoryTabState.Empty;

    /// <summary>
    /// Gets a value indicating whether the "Showing" line shows.
    /// </summary>
    public bool HasShowing => Showing is not null;

    /// <summary>
    /// Gets a value indicating whether the footer's link to the settings shows.
    /// </summary>
    public bool CanChangeRetention => settings is not null;

    /// <summary>
    /// Gets a value indicating whether older changes can be loaded.
    /// </summary>
    internal bool HasOlder => next is not null;

    /// <summary>
    /// Gets a task for the latest load, for tests.
    /// </summary>
    internal Task Loading { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Shows another item's history, or none.
    /// </summary>
    /// <param name="id">The item.</param>
    /// <param name="name">The file's name while several items are selected, or <see langword="null"/>.</param>
    public void SetItem(Id<MediaItem>? id, string? name)
    {
        showingName = name;
        Showing = name is null ? null : localizer.Format("History_Showing", name);
        if (itemId == id)
        {
            return;
        }

        itemId = id;
        Forget();
        if (isOpen)
        {
            Loading = LoadAsync();
        }
    }

    /// <summary>
    /// Tells whether the tab is the open one. It reads the history only then.
    /// </summary>
    /// <param name="open">Whether it's open.</param>
    public void SetOpen(bool open)
    {
        if (isOpen == open)
        {
            return;
        }

        isOpen = open;
        if (open && isStale)
        {
            Loading = LoadAsync();
        }
    }

    /// <summary>
    /// Reads the history again, keeping what's open, when something changed the items.
    /// </summary>
    /// <param name="ids">The changed items, or <see langword="null"/> for any, as after a pruned history.</param>
    public void OnChanged(IReadOnlyCollection<Id<MediaItem>>? ids)
    {
        if (itemId is not { } id || (ids is not null && !ids.Contains(id)))
        {
            return;
        }

        isStale = true;
        if (isOpen)
        {
            Loading = LoadAsync();
        }
    }

    /// <summary>
    /// Loads the next page of older changes.
    /// </summary>
    /// <returns>A task that completes when they are added.</returns>
    public Task LoadMoreAsync()
    {
        if (next is not { } before || itemId is not { } id || !Loading.IsCompleted)
        {
            return Loading;
        }

        return Loading = LoadOlderAsync(id, before);
    }

    private void Forget()
    {
        ++loads;
        isStale = true;
        next = null;
        SelectedChange = null;
        Changes.Clear();
        State = HistoryTabState.None;
    }

    private async Task LoadAsync()
    {
        var load = ++loads;
        if (itemId is not { } id)
        {
            State = HistoryTabState.None;
            return;
        }

        isStale = false;
        try
        {
            // The same number again, so a refresh keeps the older pages the user has scrolled to.
            var reading = ReadAsync(id, Math.Max(Changes.Count, GetItemHistoryQuery.DefaultLimit));
            if (State is HistoryTabState.None or HistoryTabState.Failed)
            {
                State = HistoryTabState.None;
                await Task.WhenAny(reading, Task.Delay(SkeletonDelay, clock));
                if (load == loads && !reading.IsCompleted)
                {
                    State = HistoryTabState.Loading;
                }
            }

            var (page, read) = await reading;
            if (load != loads)
            {
                return;
            }

            retention = read;
            next = page.Next;
            Merge(page.Entries);
            ShowFooter();
            State = Changes.Count == 0 ? HistoryTabState.Empty : HistoryTabState.Changes;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogLoadFailed(logger, ex);
            if (load != loads)
            {
                return;
            }

            isStale = true;
            next = null;
            Changes.Clear();
            State = HistoryTabState.Failed;
        }
    }

    private async Task<(ItemHistoryPage Page, HistorySettings? Settings)> ReadAsync(Id<MediaItem> id, int limit)
    {
        var page = await sender.Send(new GetItemHistoryQuery(id, null, limit));
        return (page, await sender.Send(new GetHistorySettingsQuery()));
    }

    private async Task LoadOlderAsync(Id<MediaItem> id, long before)
    {
        var load = loads;
        try
        {
            var page = await sender.Send(new GetItemHistoryQuery(id, before));
            if (load != loads)
            {
                return;
            }

            next = page.Next;
            foreach (var entry in page.Entries.Where(entry => Changes.All(change => change.OperationId != entry.Operation.OperationId)))
            {
                var change = new HistoryChangeViewModel(entry.Operation.OperationId) { Entry = entry };
                Describe(change);
                Changes.Add(change);
            }

            ShowDays();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The pages shown stay; scrolling down again tries again.
            LogLoadFailed(logger, ex);
        }
    }

    // Keeps the card of a change that's still there, so its open state, the focus and the scroll position stay.
    private void Merge(IReadOnlyList<ItemHistoryEntry> entries)
    {
        var ids = entries.Select(entry => entry.Operation.OperationId).ToHashSet();
        for (var i = Changes.Count - 1; i >= 0; i--)
        {
            if (!ids.Contains(Changes[i].OperationId))
            {
                Changes.RemoveAt(i);
            }
        }

        for (var i = 0; i < entries.Count; i++)
        {
            var id = entries[i].Operation.OperationId;
            var at = i;
            while (at < Changes.Count && Changes[at].OperationId != id)
            {
                at++;
            }

            if (at == Changes.Count)
            {
                Changes.Insert(i, new HistoryChangeViewModel(id));
            }
            else if (at != i)
            {
                Changes.Move(at, i);
            }

            Changes[i].Entry = entries[i];
            Describe(Changes[i]);
        }

        ShowDays();
    }

    private void Describe(HistoryChangeViewModel change)
    {
        var entry = change.Entry!;
        var rows = texts.Rows(entry);
        change.Title = texts.Title(entry);
        change.IconKey = HistoryTexts.IconKey(entry.Operation.Kind);
        change.Model = entry.Operation.Kind == Domain.Metadata.History.MetadataOperationKind.Analysis && !entry.IsFirstValues ? entry.ModelName : null;
        change.Time = entry.ChangedAt.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);
        if (!rows.SequenceEqual(change.Rows))
        {
            change.Rows = rows;
        }

        ShowMoreText(change);
        change.RestoreAllName = localizer.Format("History_Restore_AllName", rows.Count);
        var day = DayText(entry.ChangedAt).ToLower(CultureInfo.CurrentCulture);
        var fields = rows.Count == 0
            ? string.Empty
            : ", " + localizer.Counted("History_Change_Fields", rows.Count, rows.Count, string.Join(", ", rows.Select(row => row.Label)));
        change.AutomationName = $"{change.Title}, {day} {change.Time}{fields}";
    }

    private void ShowMoreText(HistoryChangeViewModel change) =>
        change.MoreText = change.IsOpen
            ? localizer.Get("History_ShowLess")
            : localizer.Counted("History_ShowMore", change.Rows.Count - HistoryChangeViewModel.ClosedRows);

    private void ShowDays()
    {
        string? above = null;
        foreach (var change in Changes)
        {
            var day = DayText(change.Entry!.ChangedAt);
            change.Day = day == above ? null : day;
            above = day;
        }
    }

    private string DayText(DateTimeOffset time)
    {
        var date = DateOnly.FromDateTime(time.ToLocalTime().DateTime);
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        return date == today ? localizer.Get("Activity_Today")
            : date == today.AddDays(-1) ? localizer.Get("Activity_Yesterday")
            : date.ToString("D", CultureInfo.CurrentCulture);
    }

    private void ShowFooter()
    {
        if (retention is null)
        {
            Footer = string.Empty;
            return;
        }

        var cutoff = retention.Retention.CutoffAt(clock.GetUtcNow());
        Footer = retention.Retention == HistoryRetention.Forever ? localizer.Get("History_KeptForever")
            : retention.StartedAt > cutoff ? localizer.Format("History_StartsOn", Format.Date(retention.StartedAt))
            : localizer.Format("History_KeptFor", HistoryTexts.Retention(localizer, retention.Retention));
    }

    private void Retext()
    {
        Showing = showingName is null ? null : localizer.Format("History_Showing", showingName);
        foreach (var change in Changes)
        {
            Describe(change);
        }

        ShowDays();
        ShowFooter();
    }

    [RelayCommand]
    private void Retry() => Loading = LoadAsync();

    [RelayCommand]
    private void ChangeRetention()
    {
        if (historySettings is not null)
        {
            historySettings.IsRevealWanted = true;
        }

        settings?.Show(SettingCategories.Library);
    }

    [RelayCommand]
    private void ToggleOpen(HistoryChangeViewModel change)
    {
        change.IsOpen = change.HasMore && !change.IsOpen;
        ShowMoreText(change);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't read the edit history of an item")]
    private static partial void LogLoadFailed(ILogger logger, Exception exception);
}
