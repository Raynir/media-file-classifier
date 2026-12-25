using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Common.Notifications;

namespace MediaFileClassifier.Ui.Processing;

/// <summary>
/// Says when analysis the user started will run, when a limit holds AI analysis (E05-S06), with "Run now"
/// for just that job. Work the app starts itself doesn't go through here.
/// </summary>
/// <param name="limits">The processing level.</param>
/// <param name="notifications">Shows the toast.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="jobs">The open library's scheduler.</param>
public sealed class HeldAnalysisNotifier(
    ProcessingLimitStatus limits,
    INotificationService notifications,
    Localizer localizer,
    IJobSystem? jobs = null)
{
    /// <summary>
    /// Tells about a job just queued, if it has to wait.
    /// </summary>
    /// <param name="jobId">The job.</param>
    /// <param name="count">The items it analyzes.</param>
    public void Queued(Id<ProcessingJob> jobId, int count)
    {
        // The limit may be newer than what was last shown: it's read again.
        limits.Refresh();
        var scheduler = jobs?.Current;
        if (!limits.IsAiHeld || count <= 0 || scheduler is null || scheduler.IsPaused || scheduler.IsPoolPaused(ResourcePool.Ai))
        {
            return;
        }

        var message = new LimitText(localizer, limits.Clock).Toast(limits.State, count);
        var runNow = new NotificationAction(localizer.Get("Limit_RunNow"), () => scheduler.RunNowAsync(jobId));
        notifications.Notify(new Notification(message, NotificationSeverity.Info, runNow, AlwaysShow: true));
    }
}
