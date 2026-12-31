using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.UseCases.Common.Notifications;

namespace MediaFileClassifier.Ui.Tests.Notifications;

/// <summary>
/// Tests for where a notification appears (E15-S03-T02), the table of the design's section 1.
/// </summary>
public sealed class NotificationRouteTests
{
    [Theory]

    // Results.
    [InlineData(NotificationSeverity.Success, true, false, 60, AppPresenceState.InFront, true, true, false)]
    [InlineData(NotificationSeverity.Success, true, false, 60, AppPresenceState.InBackground, true, false, true)]
    [InlineData(NotificationSeverity.Info, true, false, 60, AppPresenceState.InBackground, true, false, true)]
    [InlineData(NotificationSeverity.Success, true, false, 60, AppPresenceState.Hidden, true, false, false)]

    // Short work, at the limit, and of unknown length.
    [InlineData(NotificationSeverity.Success, true, false, 9, AppPresenceState.InBackground, true, true, false)]
    [InlineData(NotificationSeverity.Success, true, false, 10, AppPresenceState.InBackground, true, false, true)]
    [InlineData(NotificationSeverity.Success, true, false, -1, AppPresenceState.InBackground, true, false, true)]
    [InlineData(NotificationSeverity.Success, true, false, 9, AppPresenceState.Hidden, true, false, false)]

    // News that stays until it is closed.
    [InlineData(NotificationSeverity.Info, true, true, -1, AppPresenceState.InBackground, true, true, true)]
    [InlineData(NotificationSeverity.Info, true, true, -1, AppPresenceState.Hidden, true, true, false)]

    // Problems, however short the work was.
    [InlineData(NotificationSeverity.Warning, true, false, 1, AppPresenceState.InFront, true, true, false)]
    [InlineData(NotificationSeverity.Warning, true, false, 1, AppPresenceState.InBackground, true, true, true)]
    [InlineData(NotificationSeverity.Error, true, false, 60, AppPresenceState.InBackground, true, true, true)]
    [InlineData(NotificationSeverity.Error, true, false, 60, AppPresenceState.Hidden, true, true, true)]

    // Not kept.
    [InlineData(NotificationSeverity.Info, false, false, -1, AppPresenceState.InBackground, true, true, false)]
    [InlineData(NotificationSeverity.Warning, false, false, -1, AppPresenceState.Hidden, true, true, false)]

    // Off, not installed or turned off in Windows: as in front.
    [InlineData(NotificationSeverity.Success, true, false, 60, AppPresenceState.InBackground, false, true, false)]
    [InlineData(NotificationSeverity.Success, true, false, 60, AppPresenceState.Hidden, false, true, false)]
    [InlineData(NotificationSeverity.Error, true, false, 60, AppPresenceState.Hidden, false, true, false)]
    public void EachCase_GoesWhereTheDesignSays(
        NotificationSeverity severity, bool kept, bool sticky, int seconds, AppPresenceState presence, bool isSystemOn, bool toast, bool system)
    {
        var notification = new Notification("a", severity, Sticky: sticky)
        {
            Kept = kept,
            Duration = seconds < 0 ? null : TimeSpan.FromSeconds(seconds),
        };

        Assert.Equal(new NotificationRoute(toast, system), NotificationRoute.For(notification, presence, isSystemOn));
    }
}
