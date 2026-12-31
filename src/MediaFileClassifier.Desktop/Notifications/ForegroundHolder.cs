using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Desktop.Platform;

namespace MediaFileClassifier.Desktop.Notifications;

/// <summary>
/// Keeps the right to come to the front from a click on a notification until the app's window is there. Windows gives it
/// to the process when it passes the click, but the window takes seconds to open and then only blinked in the taskbar. So a
/// tiny window, outside the screen, takes the foreground at once, and the app's window takes it over from there.
/// </summary>
internal sealed class ForegroundHolder : IDisposable
{
    private const uint ToolWindow = 0x80;
    private const uint VisiblePopup = 0x90000000;
    private const int OffScreen = -32000;
    private const uint QuitMessage = 0x12;

    private readonly ManualResetEventSlim ready = new();
    private readonly Thread thread;
    private uint threadId;

    /// <summary>
    /// Initializes a new instance of the <see cref="ForegroundHolder"/> class and takes the foreground.
    /// </summary>
    public ForegroundHolder()
    {
        thread = new Thread(Run) { IsBackground = true, Name = "Notification foreground" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
    }

    /// <summary>
    /// Gets a value indicating whether Windows let the process take the foreground.
    /// </summary>
    public bool IsHeld { get; private set; }

    /// <summary>
    /// Brings the app's window to the front when it opens, and lets go.
    /// </summary>
    /// <param name="lifetime">The app's lifetime.</param>
    public void HandOverTo(IClassicDesktopStyleApplicationLifetime lifetime) => lifetime.Startup += (_, _) =>
    {
        if (lifetime.MainWindow is not { } window)
        {
            Dispose();
            return;
        }

        window.Opened += OnOpened;

        void OnOpened(object? sender, EventArgs args)
        {
            window.Opened -= OnOpened;
            window.Activate();
            Dispose();
        }
    };

    /// <summary>
    /// Lets go of it. Call it once the app's window is active, or when another process has got the right.
    /// </summary>
    public void Dispose()
    {
        // Fails when the thread is gone already, which is fine.
        _ = NativeMethods.PostThreadMessageW(threadId, QuitMessage, 0, 0);
        thread.Join();
        ready.Dispose();
    }

    private void Run()
    {
        threadId = NativeMethods.GetCurrentThreadId();
        var window = NativeMethods.CreateWindowExW(ToolWindow, "Static", null, VisiblePopup, OffScreen, OffScreen, 1, 1, 0, 0, 0, 0);

        // Creating the window gave the thread a message queue, so Dispose reaches it from here on.
        IsHeld = window != 0 && NativeMethods.SetForegroundWindow(window);
        ready.Set();
        while (window != 0 && NativeMethods.GetMessageW(out var message, 0, 0, 0) > 0)
        {
            _ = NativeMethods.DispatchMessageW(message);
        }

        if (window != 0)
        {
            _ = NativeMethods.DestroyWindow(window);
        }
    }
}
