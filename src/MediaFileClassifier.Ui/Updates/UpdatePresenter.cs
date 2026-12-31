using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Updates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Updates;

/// <summary>
/// Starts auto-update once the window is up and the last library opened, never before (D837), and shows its toasts:
/// "Update 1.6.1 is available" once per release, "Updated to 1.6.1" on the first start of a new version (D842), and
/// "The update couldn't be applied" when the installer failed (D841).
/// </summary>
/// <param name="service">The update service.</param>
/// <param name="notifications">Shows the toasts.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="logger">The log.</param>
public sealed partial class UpdatePresenter(UpdateService service, INotificationService notifications, Localizer localizer, ILogger<UpdatePresenter>? logger = null)
{
    /// <summary>The key of the announcement toast, so a newer release replaces it.</summary>
    public const string AvailableKey = "update.available";

    private readonly ILogger log = (ILogger?)logger ?? NullLogger.Instance;

    /// <summary>
    /// Waits for the startup, then shows the after-update toasts and starts the checks.
    /// </summary>
    /// <param name="startup">The startup to wait for: the last library opening.</param>
    /// <returns>A task that completes once the checks started.</returns>
    public async Task StartAfterAsync(Task startup)
    {
        ArgumentNullException.ThrowIfNull(startup);

        try
        {
            await startup;
        }
        catch (Exception ex)
        {
            // The library's own failure is reported where it opens; updates still work.
            LogStartupFailed(log, ex);
        }

        try
        {
            if (service.TakeApplyFailure() is { } current)
            {
                notifications.Notify(new Notification(
                    localizer.Format("Update_Error_Apply", current),
                    NotificationSeverity.Error,
                    new NotificationAction(localizer.Get("Update_Details"), ShellCommands.OpenLogFolder) { IsLasting = true }) { IsAboutApp = true });
            }
            else if (service.TakeUpdatedTo() is { } version)
            {
                notifications.Notify(new Notification(
                    localizer.Format("Update_Done_Toast", version),
                    NotificationSeverity.Success,
                    new NotificationAction(localizer.Get("Update_WhatsNew"), UpdateCommands.WhatsNew) { IsLasting = true }) { Kept = true, IsAboutApp = true });
            }

            service.Announced += (_, update) => notifications.Notify(new Notification(
                localizer.Format("Update_Toast_Available", update.Version),
                NotificationSeverity.Info,
                new NotificationAction(localizer.Get("Update_Toast_View"), UpdateCommands.View) { IsLasting = true },
                Key: AvailableKey,
                Sticky: true) { Kept = true, IsAboutApp = true, Title = localizer.Get("SystemNotification_UpdateAvailable") });
            service.Start();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            LogStartFailed(log, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The startup failed before the update checks started")]
    private static partial void LogStartupFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The update checks couldn't start")]
    private static partial void LogStartFailed(ILogger logger, Exception exception);
}
