using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.StatusBar;

namespace MediaFileClassifier.Ui.Backups;

/// <summary>
/// Shows the running backup in the status bar once its window is closed; a click opens the window again (E02-S09).
/// </summary>
/// <param name="runner">The backup.</param>
/// <param name="dialogs">Opens the window.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="scheduler">Makes the automatic backups, which start being followed with the status bar.</param>
public sealed class BackupStatusSegment(LibraryBackupRunner runner, IBackupDialogs dialogs, Localizer localizer, LibraryBackupScheduler? scheduler = null) : IStatusBarContributor
{
    private const string SegmentId = "library.backup";

    /// <inheritdoc />
    public void Register(StatusBarViewModel statusBar)
    {
        ArgumentNullException.ThrowIfNull(statusBar);

        var segment = new StatusBarSegment(SegmentId, StatusBarSide.Right, 3)
        {
            Command = new AsyncRelayCommand(dialogs.ShowBackUpAsync),
            IconKey = "Icon.Download",
            IsVisible = false,
        };
        statusBar.Add(segment);
        runner.Changed += (_, _) => Update(segment);
        Update(segment);
        scheduler?.Start();
    }

    private void Update(StatusBarSegment segment)
    {
        segment.IsVisible = runner.State == BackupRunState.Running;
        if (segment.IsVisible)
        {
            segment.Text = runner is { Stage: not LibraryBackupStage.Checking, Fraction: { } fraction }
                ? localizer.Format("Backup_Status_Percent", (int)(fraction * 100))
                : localizer.Get("Backup_Status");
        }
    }
}
