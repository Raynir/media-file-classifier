using MediaFileClassifier.Ui.Shell;

namespace MediaFileClassifier.Ui.Tests.Notifications;

/// <summary>
/// Says where the app is without a window.
/// </summary>
internal sealed class FakeAppPresence : IAppPresence
{
    public event EventHandler? Activated;

    public AppPresenceState State { get; private set; } = AppPresenceState.InFront;

    public int BroughtToFront { get; private set; }

    public Task NoDialog { get; set; } = Task.CompletedTask;

    public void Set(AppPresenceState state)
    {
        State = state;
        if (state == AppPresenceState.InFront)
        {
            Activated?.Invoke(this, EventArgs.Empty);
        }
    }

    public void BringToFront()
    {
        BroughtToFront++;
        Set(AppPresenceState.InFront);
    }

    public Task WhenNoDialogAsync() => NoDialog;
}
