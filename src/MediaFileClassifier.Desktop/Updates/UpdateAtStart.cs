using MediaFileClassifier.Desktop.Notifications;
using MediaFileClassifier.Infrastructure.Abstractions.Updates;

namespace MediaFileClassifier.Desktop.Updates;

/// <summary>
/// Decides whether a start installs an update that was downloaded earlier (MFC-1249).
/// </summary>
internal static class UpdateAtStart
{
    /// <summary>
    /// Not for a click on a notification, which should open the app at once, and not while another copy runs, which
    /// installing would close. The update then waits for a later start or for the last copy to quit.
    /// </summary>
    /// <param name="args">The command line.</param>
    /// <param name="copies">Finds other running copies.</param>
    /// <returns><see langword="true"/> to install a waiting update before the app starts.</returns>
    public static bool IsAllowed(string[] args, IRunningAppCopies copies)
        => !args.Contains(NotificationIdentity.ClickArgument) && !copies.IsAnotherRunning();
}
