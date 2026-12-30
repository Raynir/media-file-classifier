using MediaFileClassifier.Ui.StatusBar;

namespace MediaFileClassifier.Ui.Notifications;

/// <summary>
/// Puts the bell at the right end of the status bar (E15-S02-T02).
/// </summary>
public sealed class NotificationBellSegment(NotificationBellViewModel bell) : IStatusBarContributor
{
    /// <summary>The segment's ID.</summary>
    public const string SegmentId = "notifications.bell";

    /// <inheritdoc />
    public void Register(StatusBarViewModel statusBar)
    {
        ArgumentNullException.ThrowIfNull(statusBar);

        // Right-side orders count from the right edge: the lowest is the last one.
        statusBar.Add(new StatusBarSegment(SegmentId, StatusBarSide.Right, int.MinValue) { Content = bell });
    }
}
