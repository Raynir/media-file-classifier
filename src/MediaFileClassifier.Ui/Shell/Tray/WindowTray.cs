using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Ui.Views.Browser;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.Shell.Tray;

/// <summary>
/// How an attempt to hide the main window ended.
/// </summary>
public enum HideResult
{
    /// <summary>The window is hidden and the icon shows.</summary>
    Hidden,

    /// <summary>Another window of the app stays open, so the main window does too.</summary>
    Refused,

    /// <summary>There is no tray icon, so nothing would bring the window back.</summary>
    Unavailable,
}

/// <summary>
/// Hides the main window to the system tray and brings it back (E05-S07). The icon shows only while the window is
/// hidden (D1344). Use it on the UI thread.
/// </summary>
/// <param name="status">What the icon says.</param>
/// <param name="pause">Pauses and resumes processing from the icon's menu.</param>
/// <param name="clock">The clock.</param>
/// <param name="logger">Logger.</param>
/// <param name="settings">Holds the setting the icon's menu changes.</param>
/// <param name="work">Follows the work while the window is hidden.</param>
/// <param name="icon">The icon, or <see langword="null"/> where there is no tray.</param>
public sealed partial class WindowTray(
    TrayStatus status,
    ProcessingPause pause,
    TimeProvider clock,
    ILogger<WindowTray> logger,
    ITrayIcon? icon = null,
    ISettingsStore? settings = null,
    HiddenWork? work = null) : IDisposable
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(1);

    private Window? window;
    private UiTimer? timer;
    private TrayContent? shown;
    private IInputElement? focused;
    private WindowState stateBeforeHiding;

    /// <summary>
    /// Raised when the app should quit: the user chose Quit in the icon's menu, or the work is done and they wanted that.
    /// </summary>
    public event EventHandler? QuitRequested;

    /// <summary>
    /// Gets a value indicating whether the window can be hidden.
    /// </summary>
    public bool CanHide => icon is { IsAvailable: true };

    /// <summary>
    /// Gets when the window was hidden, or <see langword="null"/> while it shows.
    /// </summary>
    public DateTimeOffset? HiddenSince { get; private set; }

    /// <summary>
    /// Gets or sets a value indicating whether the app is quitting: a second start must not wait for this copy then.
    /// </summary>
    public bool IsQuitting { get; set; }

    /// <summary>
    /// Says which window hides.
    /// </summary>
    /// <param name="mainWindow">The main window.</param>
    public void Attach(Window mainWindow)
    {
        ArgumentNullException.ThrowIfNull(mainWindow);

        window = mainWindow;
        mainWindow.Closed += (_, _) => Leave();
        if (icon is null)
        {
            return;
        }

        icon.OpenRequested += (_, _) => Show();
        icon.QuitRequested += (_, _) => QuitRequested?.Invoke(this, EventArgs.Empty);
        icon.QuitWhenDoneRequested += (_, _) => ToggleQuitWhenDone();
        icon.PauseRequested += (_, _) =>
        {
            pause.Toggle();
            Update();

            // The status bar's text, which the icon says too, follows in a moment.
            Dispatcher.UIThread.Post(Update, DispatcherPriority.Background);
        };
    }

    /// <summary>
    /// Hides the window and shows the icon. The app's other windows close first.
    /// </summary>
    /// <returns>How it ended.</returns>
    public HideResult TryHide()
    {
        if (window is null || icon is null || !icon.IsAvailable)
        {
            LogNoIcon();
            return HideResult.Unavailable;
        }

        if (HiddenSince is not null)
        {
            return HideResult.Hidden;
        }

        foreach (var owned in window.OwnedWindows.ToArray())
        {
            owned.Close();
        }

        if (window.OwnedWindows.Count > 0)
        {
            return HideResult.Refused;
        }

        status.Begin();
        if (!Refresh())
        {
            Leave();
            LogNoIcon();
            return HideResult.Unavailable;
        }

        // Showing it again must not center it.
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        focused = window.FocusManager?.GetFocusedElement();
        // The full-screen viewer (D1369) comes back full screen.
        stateBeforeHiding = window.WindowState is WindowState.Maximized or WindowState.FullScreen ? window.WindowState : WindowState.Normal;
        HiddenSince = clock.GetUtcNow();
        window.Hide();
        timer = new UiTimer(clock, RefreshInterval);
        timer.Tick += (_, _) =>
        {
            Update();
            _ = FollowWorkAsync();
        };
        timer.Start();
        work?.Begin();
        _ = FollowWorkAsync();
        return HideResult.Hidden;
    }

    /// <summary>
    /// Brings the window back to the front with its size, place, page and selection, and takes the icon away.
    /// </summary>
    public void Show()
    {
        if (window is null || HiddenSince is null)
        {
            return;
        }

        window.Show();
        Leave();

        // Avalonia shows a window again in the state the app last set, so one the user maximized comes back at its normal size.
        window.WindowState = stateBeforeHiding;
        window.Activate();
        if (focused is Control { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } control && TopLevel.GetTopLevel(control) == window)
        {
            control.Focus();
        }
        else if (focused is not null)
        {
            // What had the focus is gone, such as a row of a finished job: the list takes it (E05-S07).
            var list = window.GetVisualDescendants().OfType<ThumbnailGridView>().FirstOrDefault(view => view.IsEffectivelyVisible);
            (list?.DataContext as ThumbnailGridViewModel)?.RequestFocus();
        }

        focused = null;
    }

    /// <inheritdoc />
    public void Dispose() => timer?.Dispose();

    private void Leave()
    {
        timer?.Dispose();
        timer = null;
        shown = null;
        HiddenSince = null;
        status.End();
        work?.End();
        icon?.Hide();
    }

    private async Task FollowWorkAsync()
    {
        if (work is not null && !IsQuitting && await work.ShouldQuitAsync().ConfigureAwait(true) && HiddenSince is not null && !IsQuitting)
        {
            QuitRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ToggleQuitWhenDone()
    {
        try
        {
            settings?.SetValue(KnownSettings.QuitWhenDone, !settings.Get(KnownSettings.QuitWhenDone));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogNotSaved(exception);
        }

        // Also when nothing changed: the menu may have moved the check mark by itself.
        shown = null;
        Update();
    }

    private void Update()
    {
        if (HiddenSince is not null && !Refresh())
        {
            // An icon that no longer works must not be the only way back.
            LogNoIcon();
            Show();
        }
    }

    private bool Refresh()
    {
        var content = status.Read();
        if (content == shown)
        {
            return true;
        }

        if (!icon!.Show(content))
        {
            return false;
        }

        shown = content;
        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The tray icon couldn't be shown, so the window isn't hidden")]
    private partial void LogNoIcon();

    [LoggerMessage(Level = LogLevel.Warning, Message = "The choice to quit when the work is done couldn't be saved")]
    private partial void LogNotSaved(Exception exception);
}
