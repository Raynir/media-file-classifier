using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Diagnostics;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.UseCases.Diagnostics;

namespace MediaFileClassifier.Ui.Tests.Diagnostics;

/// <summary>
/// Tests for the "didn't close properly" card and its viewer (E19-S08-T01, D852).
/// </summary>
public sealed class CrashReportViewModelTests
{
    private static readonly DateTimeOffset LastRun = new(2026, 12, 11, 14, 2, 0, TimeSpan.Zero);

    [Fact]
    public Task Show_OpensTheSummary_WithTheLastRunAndVersion() => TestApp.RunAsync(() =>
    {
        var bed = new Bed();

        bed.Card.Show(Report("report text"));

        Assert.True(bed.Card.IsOpen);
        Assert.True(bed.Card.IsSummary);
        Assert.Equal(Localizer.Current.Format("Crash_LastRun", Format.DateTime(LastRun), "1.6.0"), bed.Card.LastRunText);
        Assert.Equal("report text", bed.Card.ReportText);
        Assert.Equal(string.Empty, bed.Card.Caption);
    });

    [Fact]
    public Task ViewAndBack_SwitchBetweenTheSummaryAndTheViewer_AndDismissCloses() => TestApp.RunAsync(() =>
    {
        var bed = new Bed();
        bed.Card.Show(Report("report text"));

        bed.Card.ViewCommand.Execute(null);
        var viewing = bed.Card.IsViewing;
        bed.Card.BackCommand.Execute(null);
        var back = bed.Card.IsSummary;
        bed.Card.DismissCommand.Execute(null);

        Assert.True(viewing);
        Assert.True(back);
        Assert.False(bed.Card.IsOpen);
    });

    [Fact]
    public Task Copy_PutsTheShownText_OnTheClipboard_AndSaysCopiedForThreeSeconds() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed();
        bed.Card.Show(Report("exact text"));

        await bed.Card.CopyCommand.ExecuteAsync(null);
        var label = bed.Card.CopyLabel;
        bed.Clock.Advance(CrashReportViewModel.CopiedDuration - TimeSpan.FromMilliseconds(1));
        var stillCopied = bed.Card.IsCopied;
        bed.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await TestWait.UntilAsync(() => !bed.Card.IsCopied, () => "the Copy button says Copy again");

        Assert.Equal("exact text", bed.Clipboard.Text);
        Assert.Equal(Localizer.Current.Get("Crash_Copied"), label);
        Assert.True(stillCopied);
        Assert.Equal(Localizer.Current.Get("Crash_Copy"), bed.Card.CopyLabel);
        Assert.Equal(Localizer.Current.Get("Crash_CopiedNote"), bed.Card.Caption);
    });

    [Fact]
    public Task Save_WritesTheShownText_AndShowsTheFileNameOnly() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed();
        bed.Card.Show(Report("exact text", file: @"C:\logs\crash-reports\crash-20261211-140200.txt"));

        await bed.Card.SaveCommand.ExecuteAsync(null);
        await bed.Card.OpenSavedFolderCommand.ExecuteAsync(null);

        Assert.Equal(("crash-20261211-140200.txt", "exact text"), (bed.Saver.SuggestedName, bed.Saver.Text));
        Assert.Equal(Localizer.Current.Format("Crash_Saved", "mine.txt"), bed.Card.Caption);
        Assert.False(bed.Card.IsCaptionError);
        Assert.Equal([@"D:\Reports"], bed.Folders.Opened);
    });

    [Fact]
    public Task Save_WhenItFails_SaysWhy() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed();
        bed.Saver.Failure = new IOException("The disk is full.");
        bed.Card.Show(Report("text"));

        await bed.Card.SaveCommand.ExecuteAsync(null);

        Assert.Equal(Localizer.Current.Format("Crash_SaveFailed", "The disk is full."), bed.Card.Caption);
        Assert.True(bed.Card.IsCaptionError);
        Assert.False(bed.Card.CanOpenSavedFolder);
    });

    [Fact]
    public Task Save_Cancelled_SaysNothing() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed();
        bed.Saver.Cancel = true;
        bed.Card.Show(Report("text"));

        await bed.Card.SaveCommand.ExecuteAsync(null);

        Assert.False(bed.Card.HasCaption);
    });

    [Fact]
    public Task Show_WithNoLog_TurnsCopyAndSaveOff() => TestApp.RunAsync(() =>
    {
        var bed = new Bed();

        bed.Card.Show(Report("text", hasLog: false));

        Assert.False(bed.Card.CopyCommand.CanExecute(null));
        Assert.False(bed.Card.SaveCommand.CanExecute(null));
    });

    [Fact]
    public Task ReportOnGitHub_OpensTheNewIssuePage_WithNothingInTheAddress() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed();
        bed.Card.Show(Report("secret report"));

        await bed.Card.ReportOnGitHubCommand.ExecuteAsync(null);

        var address = Assert.Single(bed.Links.Opened);
        Assert.Equal("https://github.com/Raynir/media-file-classifier/issues/new", address.AbsoluteUri);
        Assert.Empty(address.Query);
    });

    [Fact]
    public Task Copy_WhenTheClipboardIsBusy_SaysSo_AndDoesNotSayCopied() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed();
        bed.Clipboard.Failure = new System.Runtime.InteropServices.ExternalException("clipboard busy");
        bed.Card.Show(Report("report"));

        await bed.Card.CopyCommand.ExecuteAsync(null);

        Assert.False(bed.Card.IsCopied);
        Assert.True(bed.Card.IsCaptionError);
        Assert.Equal(Localizer.Current.Get("Crash_CopyFailed"), bed.Card.Caption);
    });

    [Fact]
    public Task ReportOnGitHub_WhenNoBrowserOpens_ShowsTheAddress() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed();
        bed.Links.Succeeds = false;
        bed.Card.Show(Report("report"));

        await bed.Card.ReportOnGitHubCommand.ExecuteAsync(null);

        Assert.True(bed.Card.IsCaptionError);
        Assert.Contains(CrashReportViewModel.NewIssueAddress.ToString(), bed.Card.Caption, StringComparison.Ordinal);
    });

    private static CrashReport Report(string text, bool hasLog = true, string? file = null)
        => new(LastRun, "1.6.0 (a1b2c3d)", new DiagnosticsReport(text, hasLog), file);

    private sealed class Bed
    {
        public Bed() => Card = new CrashReportViewModel(Localizer.Current, Clipboard, Saver, Links, Clock, Folders);

        public ManualClock Clock { get; } = new(LastRun);

        public FakeTextClipboard Clipboard { get; } = new();

        public FakeSaver Saver { get; } = new();

        public FakeLinks Links { get; } = new();

        public FakeFolderLauncher Folders { get; } = new();

        public CrashReportViewModel Card { get; }
    }

    private sealed class FakeSaver : ITextFileSaver
    {
        public string? SuggestedName { get; private set; }

        public string? Text { get; private set; }

        public Exception? Failure { get; set; }

        public bool Cancel { get; set; }

        public Task<SavedTextFile?> SaveAsync(string title, string suggestedName, string fileTypeName, string text)
        {
            (SuggestedName, Text) = (suggestedName, text);
            return Failure is not null ? Task.FromException<SavedTextFile?>(Failure)
                : Task.FromResult(Cancel ? null : new SavedTextFile("mine.txt", @"D:\Reports"));
        }
    }

    private sealed class FakeLinks : ILinkLauncher
    {
        public List<Uri> Opened { get; } = [];

        public bool Succeeds { get; set; } = true;

        public Task<bool> OpenAsync(Uri address)
        {
            Opened.Add(address);
            return Task.FromResult(Succeeds);
        }
    }
}
