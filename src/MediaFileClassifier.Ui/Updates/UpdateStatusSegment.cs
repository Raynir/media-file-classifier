using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.StatusBar;
using MediaFileClassifier.UseCases.Updates;

namespace MediaFileClassifier.Ui.Updates;

/// <summary>
/// The update's status-bar segment (E19-S05, design 2.2): "Update available", "Downloading update 45 %", "Restart to
/// update" or "Waiting for jobs…", on the right before the other indicators, hidden when there's nothing to do. A click
/// opens the card at the matching state.
/// </summary>
/// <param name="service">The update service.</param>
/// <param name="card">The update card.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="post">Runs an action on the UI thread; tests run it at once.</param>
public sealed class UpdateStatusSegment(UpdateService service, UpdateViewModel card, Localizer localizer, Action<Action>? post = null) : IStatusBarContributor
{
    /// <summary>The segment's ID.</summary>
    public const string SegmentId = "update.status";

    private StatusBarSegment? segment;

    /// <inheritdoc />
    public void Register(StatusBarViewModel statusBar)
    {
        ArgumentNullException.ThrowIfNull(statusBar);

        // Right-side orders count from the right edge: this one sits left of the existing indicators.
        segment = statusBar.Add(new StatusBarSegment(SegmentId, StatusBarSide.Right, 10)
        {
            IconKey = "Icon.Download",
            IsVisible = false,
            Command = new AsyncRelayCommand(card.ShowAsync),
        });
        service.Changed += (_, _) => (post ?? (action => UiDispatch.Post(action)))(Show);
        localizer.Changed += (_, _) => Show();
        Show();
    }

    private void Show()
    {
        if (segment is null)
        {
            return;
        }

        segment.IsVisible = service.HasPending;
        if (!service.HasPending)
        {
            return;
        }

        segment.IconKey = service.State == UpdateState.Ready ? "Icon.Restart" : "Icon.Download";
        segment.Text = service.IsWaitingForJobs
            ? localizer.Get("Update_Segment_WaitingJobs")
            : service.State switch
            {
                UpdateState.Downloading => localizer.Format("Update_Segment_Downloading", service.DownloadPercent),
                UpdateState.Ready => localizer.Get("Update_Segment_Restart"),
                _ => localizer.Get("Update_Segment_Available"),
            };
        segment.ToolTip = localizer.Format("Update_Segment_Name", segment.Text, service.Update?.Version ?? string.Empty);
    }
}
