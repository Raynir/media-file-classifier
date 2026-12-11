using System.Collections.ObjectModel;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Search.Popup;

/// <summary>
/// The search popup host under the search box (MFC-1140, D770 to D772): one popup whose lines come from the
/// registered <see cref="ISearchPopupSection"/>s. It decides which sections show, keeps the highlight across them and
/// implements the keyboard model of D771. The search box keeps the focus; its view passes the keys to
/// <see cref="HandleKey"/>, and the text and caret through <see cref="Update"/>.
/// </summary>
public sealed partial class SearchPopupViewModel : ViewModelBase, IDisposable
{
    private readonly ISearchPopupSection[] sections;
    private readonly ILogger logger;
    private readonly List<SearchPopupItem> rows = [];
    private int highlight = -1;
    private bool hasFocus;
    private string panelText = string.Empty;
    private readonly Localizer? localizer;
    private readonly TimeProvider clock;
    private UiTimer? announceTimer;
    private DateTimeOffset lastAnnounced = DateTimeOffset.MinValue;
    private string pendingAnnouncement = string.Empty;

    /// <summary>
    /// Initializes a new instance of the <see cref="SearchPopupViewModel"/> class.
    /// </summary>
    /// <param name="sections">The registered sections, in any order.</param>
    /// <param name="logger">Logger for a section that fails.</param>
    /// <param name="localizer">UI strings for the live announcement, or <see langword="null"/> for none.</param>
    /// <param name="clock">Times the announcements, or <see langword="null"/> for the system clock.</param>
    public SearchPopupViewModel(IEnumerable<ISearchPopupSection> sections, ILogger<SearchPopupViewModel>? logger = null, Localizer? localizer = null, TimeProvider? clock = null)
    {
        this.sections = [.. sections.OrderBy(section => section.Order)];
        this.logger = logger ?? NullLogger<SearchPopupViewModel>.Instance;
        this.localizer = localizer;
        this.clock = clock ?? TimeProvider.System;
    }

    /// <summary>
    /// Raised after a row was activated, so the view puts the focus back in the box with the caret at the end.
    /// </summary>
    public event EventHandler? Activated;

    /// <summary>
    /// Raised when a row of a panel was chosen: the text to put in the box at the caret (E09-S10). The search bar
    /// inserts it and moves the caret behind it.
    /// </summary>
    public event Action<string>? TextInserted;

    /// <summary>
    /// Gets or sets where the box's current text and caret come from. The search bar sets it.
    /// </summary>
    public Func<SearchPopupContext>? ContextSource { get; set; }

    /// <summary>
    /// Gets the shortest time between two announcements; a change within it is announced when it has passed.
    /// </summary>
    public static TimeSpan AnnounceInterval { get; } = TimeSpan.FromMilliseconds(400);

    /// <summary>
    /// Gets the lines drawn: headers, rows and the separator before the footer, in order.
    /// </summary>
    public ObservableCollection<SearchPopupItem> Items { get; } = [];

    /// <summary>
    /// Gets a value indicating whether the popup is open.
    /// </summary>
    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    /// <inheritdoc />
    public void Dispose() => announceTimer?.Dispose();

    /// <summary>
    /// Gets what a screen reader says about the list ("5 suggestions", "No suggestions"), a polite live announcement
    /// that changes with the number of rows, at most once every <see cref="AnnounceInterval"/> (D773). Empty until
    /// the popup has been open.
    /// </summary>
    [ObservableProperty]
    public partial string Announcement { get; private set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether a panel (the syntax help) shows in place of the list.
    /// </summary>
    [ObservableProperty]
    public partial bool IsPanelOpen { get; private set; }

    /// <summary>
    /// Gets the open panel's title, or empty.
    /// </summary>
    [ObservableProperty]
    public partial string PanelTitle { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the open panel's intro, or empty.
    /// </summary>
    [ObservableProperty]
    public partial string PanelIntro { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the open panel's note, or empty.
    /// </summary>
    [ObservableProperty]
    public partial string PanelNote { get; private set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether some section has a panel to show, so the search box offers it.
    /// </summary>
    public bool HasPanel => sections.Any(section => section.Panel is not null);

    /// <summary>
    /// Gets the row the keyboard highlight is on, or <see langword="null"/> when the focus is in the box alone.
    /// </summary>
    public SearchPopupItem? Highlighted => highlight >= 0 ? rows[highlight] : null;

    /// <summary>
    /// Gets the number of rows (not headers) on screen.
    /// </summary>
    public int RowCount => rows.Count;

    /// <summary>
    /// Updates the popup for the box's text, as typed. It opens when the sections have rows and the box has the focus,
    /// and closes when they have none.
    /// </summary>
    /// <param name="context">The box text and caret.</param>
    public void Update(SearchPopupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // A caret move leaves the panel as it is; typing leaves it.
        if (IsPanelOpen && context.Text == panelText)
        {
            return;
        }

        if (hasFocus)
        {
            Rebuild(context, keepHighlightAt: -1);
        }
        else
        {
            Close();
        }
    }

    /// <summary>
    /// Tells the popup the box took or lost the keyboard focus. Taking it with an empty box opens the popup for the
    /// <see cref="SearchPopupMode.Empty"/> sections; losing it closes the popup.
    /// </summary>
    /// <param name="focused">Whether the box has the focus.</param>
    public void SetBoxFocus(bool focused)
    {
        hasFocus = focused;
        if (!focused)
        {
            Close();
        }
        else if (IsPanelOpen)
        {
            // The panel was opened from the "?" button and stays.
        }
        else if (CurrentContext().Mode == SearchPopupMode.Empty)
        {
            Rebuild(CurrentContext(), keepHighlightAt: -1);
        }
    }

    /// <summary>
    /// Opens the popup if any section has rows for the box's text.
    /// </summary>
    /// <returns><see langword="true"/> if the popup is open.</returns>
    public bool Open()
    {
        Rebuild(CurrentContext(), keepHighlightAt: -1);
        return IsOpen;
    }

    /// <summary>
    /// Closes the popup and clears the highlight.
    /// </summary>
    public void Close() => Close(announce: false);

    // Only a popup that closes because its rows ran out says so ("No suggestions"); one that is closed on purpose
    // (a row chosen, Esc, the focus leaving) is not news to a screen reader.
    private void Close(bool announce)
    {
        if (IsOpen)
        {
            foreach (var section in sections)
            {
                try
                {
                    section.Closed();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogSectionFailed(logger, ex, section.GetType().Name);
                }
            }
        }

        var wasOpen = IsOpen;
        ClearPanel();
        Items.Clear();
        rows.Clear();
        SetHighlight(-1);
        IsOpen = false;
        if (wasOpen && announce)
        {
            Announce(0);
        }
    }

    /// <summary>
    /// Handles a key pressed in the search box (D771).
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="modifiers">The modifier keys held.</param>
    /// <returns><see langword="true"/> if the popup used the key, so the box must not; <see langword="false"/> to leave
    /// it to the box (Enter with no highlight still searches, Esc with the popup closed still clears the box, and Tab
    /// moves on).</returns>
    public bool HandleKey(Key key, KeyModifiers modifiers)
    {
        switch (key)
        {
            case Key.Down when modifiers == KeyModifiers.Alt:
                return Open();
            case Key.Down when modifiers == KeyModifiers.None:
                return Move(forward: true);
            case Key.Up when modifiers == KeyModifiers.None:
                return Move(forward: false);
            case Key.Enter when modifiers == KeyModifiers.None:
                if (Highlighted is { } item)
                {
                    Activate(item);
                    return true;
                }

                // Searches the text now, as before; the popup is not needed any more.
                Close();
                return false;
            case Key.Escape when modifiers == KeyModifiers.None && IsOpen:
                Close();
                return true;
            case Key.Tab:
                Close();
                return false;
            case Key.Delete when modifiers == KeyModifiers.None && Highlighted is { Row.CanRemove: true } removable:
                Remove(removable);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Activates a row, as Enter or a click does.
    /// </summary>
    /// <param name="item">A row of <see cref="Items"/>.</param>
    public void Activate(SearchPopupItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Section is not { } section || (item.Row is null && !item.HasHeaderAction))
        {
            return;
        }

        if (IsPanelOpen)
        {
            Close();
            if (item.Row?.Payload is string insert)
            {
                TextInserted?.Invoke(insert);
            }

            Activated?.Invoke(this, EventArgs.Empty);
            return;
        }

        var context = CurrentContext();
        var after = SearchPopupAfter.Close;
        try
        {
            after = item.Row is { } row ? section.Activate(row, context) : section.RunHeaderAction();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogSectionFailed(logger, ex, section.GetType().Name);
        }

        if (after == SearchPopupAfter.ShowPanel && section.Panel is { } panel)
        {
            ShowPanel(panel, section);
        }
        else if (after == SearchPopupAfter.Refresh)
        {
            Rebuild(CurrentContext(), keepHighlightAt: -1);
        }
        else
        {
            Close();
        }

        Activated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Closes the open panel and returns the focus to the box (the panel's close button).
    /// </summary>
    [RelayCommand]
    public void ClosePanel()
    {
        Close();
        Activated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Shows the first section panel in place of the list, or closes it when it is open (the "?" button, E09-S10). The
    /// highlight goes to the first row.
    /// </summary>
    /// <returns><see langword="true"/> if the panel is open now.</returns>
    public bool TogglePanel()
    {
        if (IsPanelOpen)
        {
            Close();
            return false;
        }

        var owner = sections.FirstOrDefault(section => section.Panel is not null);
        if (owner?.Panel is not { } panel)
        {
            return false;
        }

        hasFocus = true;
        ShowPanel(panel, owner);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The search popup section {Section} failed and is left out")]
    private static partial void LogSectionFailed(ILogger logger, Exception exception, string section);

    private void ShowPanel(SearchPopupPanel panel, ISearchPopupSection owner)
    {
        Items.Clear();
        rows.Clear();
        foreach (var row in panel.Rows)
        {
            var item = new SearchPopupItem(SearchPopupItemKind.Row, row.Text, owner, row, isPanel: true);
            Items.Add(item);
            rows.Add(item);
        }

        panelText = CurrentContext().Text;
        PanelTitle = panel.Title;
        PanelIntro = panel.Intro;
        PanelNote = panel.Note;
        IsPanelOpen = true;
        IsOpen = true;
        SetHighlight(rows.Count > 0 ? 0 : -1);
    }

    private void ClearPanel()
    {
        if (!IsPanelOpen)
        {
            return;
        }

        IsPanelOpen = false;
        PanelTitle = string.Empty;
        PanelIntro = string.Empty;
        PanelNote = string.Empty;
    }

    private SearchPopupContext CurrentContext() => ContextSource?.Invoke() ?? new SearchPopupContext(string.Empty, 0);

    /// <summary>
    /// Removes a row that has a remove button, as Delete on the highlighted row and a click on its button do.
    /// </summary>
    /// <param name="item">A row of <see cref="Items"/>.</param>
    public void Remove(SearchPopupItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item is not { Section: { } section, Row: { CanRemove: true } row })
        {
            return;
        }

        var at = highlight;
        try
        {
            section.Remove(row);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogSectionFailed(logger, ex, section.GetType().Name);
        }

        Rebuild(CurrentContext(), keepHighlightAt: at);
    }

    // Down and Up open the popup if it's closed, then move through all rows of all sections. Past the last row the
    // highlight goes back to the box (none); Up from the box or the first row goes to the last row.
    private bool Move(bool forward)
    {
        if (!IsOpen)
        {
            if (!Open())
            {
                return false;
            }

            SetHighlight(forward ? 0 : rows.Count - 1);
            return true;
        }

        var next = forward
            ? (highlight == rows.Count - 1 ? -1 : highlight + 1)
            : (highlight <= 0 ? rows.Count - 1 : highlight - 1);
        SetHighlight(next);
        return true;
    }

    private void Rebuild(SearchPopupContext context, int keepHighlightAt)
    {
        ClearPanel();

        // A caret move or a refresh that leaves the same row keeps the highlight on it.
        var previous = highlight >= 0 ? rows[highlight] : null;
        var lines = new List<SearchPopupItem>();
        var newRows = new List<SearchPopupItem>();
        var opens = false;
        var separated = false;
        var anyRows = false;
        foreach (var section in sections)
        {
            if ((section.Modes & context.Mode) == 0)
            {
                continue;
            }

            IReadOnlyList<SearchPopupRow> sectionRows;
            try
            {
                sectionRows = section.GetRows(context);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogSectionFailed(logger, ex, section.GetType().Name);
                continue;
            }

            if (sectionRows.Count == 0)
            {
                continue;
            }

            // A footer needs another section's rows to show; it is drawn after a separator, not under a header.
            if (!section.OpensPopup && anyRows && !separated)
            {
                lines.Add(new SearchPopupItem(SearchPopupItemKind.Separator));
                separated = true;
            }

            if (!section.OpensPopup && !anyRows)
            {
                // Decided once the other sections after it are known: footers come last by order, but don't rely on it.
                continue;
            }

            if (section.Header.Length > 0)
            {
                var header = new SearchPopupItem(SearchPopupItemKind.Header, section.Header, section, headerAction: section.HeaderAction);
                lines.Add(header);

                // A header with an action is the first stop of its section for the keyboard (D771).
                if (header.HasHeaderAction)
                {
                    newRows.Add(header);
                }
            }

            foreach (var row in sectionRows)
            {
                var item = new SearchPopupItem(SearchPopupItemKind.Row, row.Text, section, row);
                lines.Add(item);
                newRows.Add(item);
            }

            anyRows = true;
            opens |= section.OpensPopup;
        }

        if (!opens)
        {
            Close(announce: true);
            return;
        }

        Items.Clear();
        foreach (var line in lines)
        {
            Items.Add(line);
        }

        rows.Clear();
        rows.AddRange(newRows);
        var same = previous is null ? -1 : rows.FindIndex(row => row.Section == previous.Section && row.Row == previous.Row && row.Kind == previous.Kind);
        SetHighlight(keepHighlightAt >= 0 ? Math.Min(keepHighlightAt, rows.Count - 1) : same);
        IsOpen = true;
        Announce(newRows.Count(row => row.IsRow));
    }

    // Said after each change of the list, at most once per AnnounceInterval: a change inside it waits for the rest of it.
    private void Announce(int count)
    {
        if (localizer is null)
        {
            return;
        }

        pendingAnnouncement = count == 0 ? localizer.Get("SearchPopup_Announce_None") : localizer.Format("SearchPopup_Announce_Count", count);
        var wait = lastAnnounced + AnnounceInterval - clock.GetUtcNow();
        if (wait <= TimeSpan.Zero)
        {
            Say();
            return;
        }

        if (announceTimer is null)
        {
            announceTimer = new UiTimer(clock, wait);
            announceTimer.Tick += (_, _) =>
            {
                announceTimer.Stop();
                Say();
            };
        }

        announceTimer.Interval = wait;
        announceTimer.Start();
    }

    private void Say()
    {
        announceTimer?.Stop();
        lastAnnounced = clock.GetUtcNow();
        Announcement = string.Empty;
        Announcement = pendingAnnouncement;
    }

    private void SetHighlight(int index)
    {
        if (highlight >= 0 && highlight < rows.Count)
        {
            rows[highlight].IsHighlighted = false;
        }

        highlight = index;
        if (index >= 0 && index < rows.Count)
        {
            rows[index].IsHighlighted = true;
        }
        else
        {
            highlight = -1;
        }

        OnPropertyChanged(nameof(Highlighted));
        OnPropertyChanged(nameof(RowCount));
    }
}
