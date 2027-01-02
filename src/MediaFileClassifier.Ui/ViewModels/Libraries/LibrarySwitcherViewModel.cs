using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Updates;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Libraries;
using MediaFileClassifier.UseCases.Libraries.RecentLibraryList;
using MediatR;

namespace MediaFileClassifier.Ui.ViewModels.Libraries;

/// <summary>
/// The library switcher above the navigation tree (E02-S08, D1007): the button with the open library's name, and the
/// list of known libraries it opens. Use it on the UI thread.
/// </summary>
public sealed partial class LibrarySwitcherViewModel : ViewModelBase, IDisposable
{
    private readonly ISender sender;
    private readonly Localizer localizer;
    private readonly LibraryOpener opener;
    private readonly LibraryDialogs dialogs;
    private readonly LibrarySwitchNotices notices;
    private readonly INotificationService notifications;
    private readonly ILibrarySession? session;
    private readonly IPlatformServices? platform;
    private readonly IFolderLauncher? launcher;
    private readonly Lazy<CommandRegistry>? commands;
    private CancellationTokenSource? checks;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibrarySwitcherViewModel"/> class.
    /// </summary>
    /// <param name="sender">Sends the commands for the recent libraries.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="opener">Opens libraries.</param>
    /// <param name="dialogs">Create and delete library.</param>
    /// <param name="notices">Removes libraries from the list, with Undo.</param>
    /// <param name="notifications">Says why an open failed once the list is closed.</param>
    /// <param name="layout">Tells whether the navigation panel is the rail.</param>
    /// <param name="session">Holds the open library, or <see langword="null"/> for none.</param>
    /// <param name="platform">Folder picker, or <see langword="null"/> for none.</param>
    /// <param name="launcher">Shows folders, or <see langword="null"/> for none.</param>
    /// <param name="commands">The app's commands, for "Check for updates".</param>
    public LibrarySwitcherViewModel(
        ISender sender,
        Localizer localizer,
        LibraryOpener opener,
        LibraryDialogs dialogs,
        LibrarySwitchNotices notices,
        INotificationService notifications,
        ShellLayout layout,
        ILibrarySession? session = null,
        IPlatformServices? platform = null,
        IFolderLauncher? launcher = null,
        Lazy<CommandRegistry>? commands = null)
    {
        ArgumentNullException.ThrowIfNull(opener);
        ArgumentNullException.ThrowIfNull(notices);

        this.sender = sender;
        this.localizer = localizer;
        this.opener = opener;
        this.dialogs = dialogs;
        this.notices = notices;
        this.notifications = notifications;
        this.session = session;
        this.platform = platform;
        this.launcher = launcher;
        this.commands = commands;
        Layout = layout;
        opener.IsOpeningChanged += OnOpeningChanged;
        notices.ListChanged += OnListChanged;
        if (session is not null)
        {
            session.CurrentChanged += OnCurrentChanged;
        }

        ShowOpen();
    }

    /// <summary>Gets the shell's layout: the button is an icon while the navigation panel is the rail.</summary>
    public ShellLayout Layout { get; }

    /// <summary>Gets the libraries in the list.</summary>
    public ObservableCollection<LibrarySwitcherRowViewModel> Rows { get; } = [];

    /// <summary>Gets or sets a value indicating whether the list is shown.</summary>
    [ObservableProperty]
    public partial bool IsListOpen { get; set; }

    /// <summary>Gets a value indicating whether a library is opening.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsOpening { get; private set; }

    /// <summary>Gets a value indicating whether no library is opening.</summary>
    public bool IsIdle => !IsOpening;

    /// <summary>Gets the text on the button.</summary>
    [ObservableProperty]
    public partial string ButtonText { get; private set; } = string.Empty;

    /// <summary>Gets the button's tooltip.</summary>
    [ObservableProperty]
    public partial string ButtonToolTip { get; private set; } = string.Empty;

    /// <summary>Gets the rail icon's tooltip.</summary>
    [ObservableProperty]
    public partial string RailToolTip { get; private set; } = string.Empty;

    /// <summary>Gets the button's accessible name.</summary>
    [ObservableProperty]
    public partial string ButtonName { get; private set; } = string.Empty;

    /// <summary>Gets what's announced to a screen reader.</summary>
    [ObservableProperty]
    public partial string Announcement { get; private set; } = string.Empty;

    /// <summary>Gets a value indicating whether the list is read and has no library.</summary>
    [ObservableProperty]
    public partial bool IsEmpty { get; private set; }

    /// <summary>Gets a value indicating whether libraries can be created, opened and deleted here.</summary>
    public bool CanUseDialogs => LibraryDialogs.IsSupported;

    // Lets a test wait for the list and the checks in the background.
    internal Task Loading { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Shows the list and reads it again.
    /// </summary>
    public void OpenList()
    {
        if (IsListOpen)
        {
            return;
        }

        IsListOpen = true;
    }

    /// <summary>
    /// Opens a library of the list. A failure shows in its row, or in a toast if the list was closed meanwhile.
    /// </summary>
    /// <param name="row">The library.</param>
    /// <returns>A task that completes once it opened or failed.</returns>
    public async Task OpenAsync(LibrarySwitcherRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (opener.IsOpening)
        {
            return;
        }

        if (row.IsOpen)
        {
            IsListOpen = false;
            return;
        }

        row.Problem = null;
        row.OtherName = null;
        var result = await opener.OpenAsync(row.Path);
        if (result is null)
        {
            return;
        }

        if (result.Error is not { } error)
        {
            IsListOpen = false;
            Announcement = localizer.Format("Switcher_AnnounceOpened", row.Name);
            return;
        }

        // The list may have been read again while the library opened.
        var shown = Rows.FirstOrDefault(other => RecentLibraries.SamePath(other.Path, row.Path)) ?? row;
        shown.Problem = error;
        var failed = localizer.Format("Switcher_Failed", row.Name, shown.Reason!);
        Announcement = failed;
        if (!IsListOpen)
        {
            notifications.Notify(new Notification(
                failed,
                NotificationSeverity.Warning,
                new NotificationAction(localizer.Get("Switcher_ShowLibraries"), LibrarySwitcherCommands.Switch) { IsLasting = true })
            {
                IsAboutApp = true,
            });
        }
    }

    /// <summary>Stops listening.</summary>
    public void Dispose()
    {
        opener.IsOpeningChanged -= OnOpeningChanged;
        notices.ListChanged -= OnListChanged;
        if (session is not null)
        {
            session.CurrentChanged -= OnCurrentChanged;
        }

        checks?.Cancel();
        checks?.Dispose();
        checks = null;
    }

    internal async Task ShowInFolderAsync(LibrarySwitcherRowViewModel row)
    {
        IsListOpen = false;
        if (launcher is not null)
        {
            await launcher.OpenFolderAsync(row.Path);
        }
    }

    internal Task RemoveAsync(LibrarySwitcherRowViewModel row) => notices.RemoveAsync(row.Path);

    internal async Task DeleteAsync(LibrarySwitcherRowViewModel row)
    {
        IsListOpen = false;
        if (await dialogs.ShowDeleteLibraryAsync(row.Path, row.Name, row.IsOpen))
        {
            await RefreshAsync();
        }
    }

    internal async Task TryAgainAsync(LibrarySwitcherRowViewModel row)
    {
        var available = await sender.Send(new CheckRecentLibraryCommand(row.Path));
        row.IsAvailable = available;
        if (!available)
        {
            row.Problem = LibraryOpenError.NotFound;
            return;
        }

        if (row.IsOpen)
        {
            row.Problem = null;
            return;
        }

        await OpenAsync(row);
    }

    internal async Task FindFolderAsync(LibrarySwitcherRowViewModel row)
    {
        if (platform is null || await platform.PickFolderAsync(localizer.Get("Switcher_FindPick")) is not { } folder)
        {
            return;
        }

        var result = await sender.Send(new ChangeRecentLibraryPathCommand(row.Path, folder.Id));

        // The picker closed the list on some systems; show what was found either way.
        OpenList();
        Loading = await ListAsync();
        var shown = Rows.FirstOrDefault(other => RecentLibraries.SamePath(other.Path, row.Path));
        row.OtherName = null;
        switch (result.Outcome)
        {
            case ChangeRecentLibraryPathOutcome.Changed:
                Loading = await ListAsync();
                if (Rows.FirstOrDefault(other => RecentLibraries.SamePath(other.Path, folder.Id)) is { } found)
                {
                    await OpenAsync(found);
                }

                break;
            case ChangeRecentLibraryPathOutcome.OtherLibrary when shown is not null:
                shown.OtherDirectory = folder.Id;
                shown.OtherName = result.FoundName;
                break;
            case ChangeRecentLibraryPathOutcome.NotALibrary when shown is not null:
                shown.Problem = LibraryOpenError.NotALibrary;
                break;
            case ChangeRecentLibraryPathOutcome.NotReadable when shown is not null:
                shown.Problem = LibraryOpenError.NotWritable;
                break;
            default:
                await RefreshAsync();
                break;
        }
    }

    internal async Task OpenOtherAsync(LibrarySwitcherRowViewModel row)
    {
        if (row.OtherDirectory is not { } directory || opener.IsOpening)
        {
            return;
        }

        var result = await opener.OpenAsync(directory);
        if (result is { Succeeded: true })
        {
            IsListOpen = false;
        }
        else if (result?.Error is { } error)
        {
            row.OtherName = null;
            row.Problem = error;
        }
    }

    internal async Task CheckForUpdatesAsync()
    {
        IsListOpen = false;
        if (commands?.Value.TryGet(UpdateCommands.CheckForUpdates, out var check) == true)
        {
            await check.ExecuteAsync();
        }
    }

    partial void OnIsListOpenChanged(bool value)
    {
        if (value)
        {
            Loading = RefreshAsync();
            return;
        }

        // Closed: the checks stop, and the reasons are forgotten.
        checks?.Cancel();
        Rows.Clear();
        IsEmpty = false;
    }

    [RelayCommand]
    private void ToggleList() => IsListOpen = !IsListOpen;

    [RelayCommand]
    private Task CreateLibraryAsync()
    {
        IsListOpen = false;
        return dialogs.ShowCreateLibraryAsync();
    }

    [RelayCommand]
    private Task OpenLibraryAsync()
    {
        IsListOpen = false;
        return opener.PickAndOpenAsync();
    }

    // Rows show at once; each one is checked on its own, so a drive that doesn't answer holds up only its row.
    private async Task RefreshAsync() => await await ListAsync();

    // Returns once the rows are there, with the task of their checks: a drive that doesn't answer holds up only its row.
    private async Task<Task> ListAsync()
    {
        checks?.Cancel();
        checks?.Dispose();
        checks = new CancellationTokenSource();
        var token = checks.Token;

        var items = await sender.Send(new ListRecentLibrariesQuery(), CancellationToken.None);
        if (token.IsCancellationRequested || !IsListOpen)
        {
            return Task.CompletedTask;
        }

        var current = session?.Current;
        var open = current?.Layout.RootDirectory;

        // A created or opened library is shown before it's recorded as recent, so a read in between doesn't have it.
        if (current is not null && !items.Any(item => RecentLibraries.SamePath(item.Path, current.Layout.RootDirectory)))
        {
            items = [new RecentLibrary(current.Layout.RootDirectory, current.Library.Name, DateTimeOffset.MaxValue), .. items];
        }

        var problems = Rows.Where(row => row.Problem is not null).ToDictionary(row => row.Path, row => row.Problem, StringComparer.OrdinalIgnoreCase);
        Rows.Clear();
        foreach (var item in items
            .OrderByDescending(item => open is not null && RecentLibraries.SamePath(item.Path, open))
            .ThenByDescending(item => item.LastOpenedAt))
        {
            var row = new LibrarySwitcherRowViewModel(item, open is not null && RecentLibraries.SamePath(item.Path, open), this, localizer);
            if (problems.TryGetValue(row.Path, out var problem) && problem != LibraryOpenError.NotFound)
            {
                row.Problem = problem;
            }

            Rows.Add(row);
        }

        IsEmpty = Rows.Count == 0;
        return Task.WhenAll(Rows.Select(row => CheckAsync(row, token)).ToArray());
    }

    private async Task CheckAsync(LibrarySwitcherRowViewModel row, CancellationToken token)
    {
        try
        {
            var available = await sender.Send(new CheckRecentLibraryCommand(row.Path), token);
            row.IsAvailable = available;
            if (!available)
            {
                row.Problem = LibraryOpenError.NotFound;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private void ShowOpen()
    {
        if (session?.Current is { } library)
        {
            var name = library.Library.Name;
            ButtonText = name;
            ButtonToolTip = name + Environment.NewLine + library.Layout.RootDirectory;
            RailToolTip = localizer.Format("Switcher_RailToolTip", name);
            ButtonName = localizer.Format("Switcher_ButtonName", name);
        }
        else
        {
            ButtonText = ButtonToolTip = RailToolTip = localizer.Get("Switcher_NoneOpen");
            ButtonName = localizer.Get("Switcher_NoneName");
        }

        if (opener.IsOpening && opener.OpeningName is { } opening)
        {
            ButtonText = ButtonToolTip = localizer.Format("Switcher_Opening", opening);
        }
    }

    private void OnOpeningChanged(object? sender, EventArgs e)
    {
        IsOpening = opener.IsOpening;
        ShowOpen();
        if (IsOpening && opener.OpeningName is { } name)
        {
            Announcement = localizer.Format("Switcher_AnnounceOpening", name);
        }
    }

    // Libraries open on background threads.
    private void OnCurrentChanged(object? sender, EventArgs e) => UiDispatch.Post(() =>
    {
        ShowOpen();
        if (IsListOpen)
        {
            Loading = RefreshAsync();
        }
    });

    private void OnListChanged(object? sender, EventArgs e)
    {
        if (IsListOpen)
        {
            Loading = RefreshAsync();
        }
    }
}
