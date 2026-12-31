using Avalonia.Controls;
using Avalonia.Threading;
using MediaFileClassifier.Ui.Shell;

namespace MediaFileClassifier.Ui.Tests.Shell;

/// <summary>
/// Tests for whether the app is in front, and how it gets there (E15-S03-T02).
/// </summary>
public sealed class WindowPresenceTests
{
    [Fact]
    public void WithoutAWindow_TheAppIsInFront()
    {
        using var presence = new WindowPresence();

        Assert.Equal(AppPresenceState.InFront, presence.State);
        presence.BringToFront();
    }

    [Fact]
    public Task HidingAndComingBack_ChangesTheState_AndSaysSo() => TestApp.RunAsync(() =>
    {
        using var bed = new TrayBed();
        using var presence = new WindowPresence();
        presence.Attach(bed.Window, bed.Tray);
        bed.Window.Activate();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(AppPresenceState.InFront, presence.State);

        bed.Tray.TryHide();
        Assert.Equal(AppPresenceState.Hidden, presence.State);

        var activated = 0;
        presence.Activated += (_, _) => activated++;
        presence.BringToFront();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(AppPresenceState.InFront, presence.State);
        Assert.True(bed.Window.IsVisible);
        Assert.True(activated > 0);
        bed.Window.Close();
        return Task.CompletedTask;
    });

    [Fact]
    public Task AMinimizedWindow_ComesBackAsItWas() => TestApp.RunAsync(() =>
    {
        using var bed = new TrayBed();
        using var presence = new WindowPresence();
        presence.Attach(bed.Window, bed.Tray);
        bed.Window.WindowState = WindowState.Maximized;
        bed.Window.WindowState = WindowState.Minimized;

        presence.BringToFront();

        Assert.Equal(WindowState.Maximized, bed.Window.WindowState);
        bed.Window.Close();
        return Task.CompletedTask;
    });

    [Fact]
    public Task AnOpenDialog_IsWaitedFor_ButNotAnOrdinaryWindow() => TestApp.RunAsync(async () =>
    {
        using var bed = new TrayBed();
        using var presence = new WindowPresence();
        presence.Attach(bed.Window, bed.Tray);
        var settings = new Window();
        settings.Show(bed.Window);
        Assert.True(presence.WhenNoDialogAsync().IsCompleted);

        var dialog = new Window();
        var shown = dialog.ShowDialog(bed.Window);
        var waiting = presence.WhenNoDialogAsync();
        Assert.False(waiting.IsCompleted);

        dialog.Close();
        await shown;
        await waiting;
        settings.Close();
        bed.Window.Close();
    });
}
