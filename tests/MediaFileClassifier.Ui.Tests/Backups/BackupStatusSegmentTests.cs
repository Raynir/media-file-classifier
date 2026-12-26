using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.StatusBar;

namespace MediaFileClassifier.Ui.Tests.Backups;

/// <summary>
/// The running backup in the status bar.
/// </summary>
public sealed class BackupStatusSegmentTests
{
    private readonly BackupBed bed = new();

    [Fact]
    public void ShowsOnlyWhileRunning_WithThePercentOfTheSlowSteps()
    {
        var statusBar = new StatusBarViewModel([new BackupStatusSegment(bed.Runner, bed.Dialogs, bed.Localizer)]);
        var segment = Assert.Single(statusBar.Right);
        Assert.False(segment.IsVisible);

        _ = bed.Runner.StartAsync("Photos", BackupBed.Folder, false);
        Assert.True(segment.IsVisible);
        Assert.Equal("Backing up library…", segment.Text);
        bed.Sender.Last.Report(LibraryBackupStage.Packing, 0.42);
        Assert.Equal("Backing up library… 42%", segment.Text);
        bed.Sender.Last.Report(LibraryBackupStage.Checking, 0.9);
        Assert.Equal("Backing up library…", segment.Text);
        segment.Command!.Execute(null);
        Assert.Equal(["back-up"], bed.Dialogs.Shown);

        bed.Sender.Last.Succeed();
        Assert.False(segment.IsVisible);
    }
}
