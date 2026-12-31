#if DEBUG
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.UseCases.Common.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Desktop.Notifications;

/// <summary>
/// <c>--windows-notifications demo</c>: raises a result and a problem in turn while the app runs, to see by hand where
/// they appear and what a click does (E15-S03-T02).
/// </summary>
internal static class NotificationDemo
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Starts it, if the command line asks for it.
    /// </summary>
    /// <param name="args">The command line.</param>
    /// <param name="services">The app's services.</param>
    public static void Start(string[] args, IServiceProvider services)
    {
        var index = Array.IndexOf(args, NotificationIdentity.TestSwitch);
        if (index >= 0 && index + 1 < args.Length && args[index + 1] == "demo")
        {
            _ = Task.Run(() => RunAsync(services.GetRequiredService<INotificationService>()));
        }
    }

    private static async Task RunAsync(INotificationService notifications)
    {
        using var timer = new PeriodicTimer(Interval);
        for (var number = 1; await timer.WaitForNextTickAsync().ConfigureAwait(false); number++)
        {
            notifications.Notify(number % 2 == 1
                ? new Notification(
                    $"Demo {number}: a result",
                    NotificationSeverity.Success,
                    new NotificationAction("Show imported items", NavigationCommands.ShowRecentlyImported) { IsLasting = true })
                {
                    Kept = true,
                    Title = $"Demo {number}: import finished",
                    Details = "A click opens Recently imported.",
                }
                : new Notification($"Demo {number}: a problem", NotificationSeverity.Error)
                {
                    Title = $"Demo {number}: backup failed",
                    Details = "A click opens the notification panel at this entry.",
                });
        }
    }
}
#endif
