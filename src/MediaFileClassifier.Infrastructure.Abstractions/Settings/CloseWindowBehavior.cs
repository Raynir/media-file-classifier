namespace MediaFileClassifier.Infrastructure.Abstractions.Settings;

/// <summary>
/// What closing the main window does (D1339).
/// </summary>
public enum CloseWindowBehavior
{
    /// <summary>Asks while work remains, and otherwise quits.</summary>
    Ask,

    /// <summary>Quits. Unfinished items continue the next time.</summary>
    Quit,

    /// <summary>Hides to the system tray while work remains, and otherwise quits.</summary>
    KeepRunningWhileWorkRemains,

    /// <summary>Always hides to the system tray while a library is open.</summary>
    AlwaysKeepRunning,
}
