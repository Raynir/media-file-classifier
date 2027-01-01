using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Export;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.ViewModels.Export;
using MediaFileClassifier.UseCases.Browsing.Selection;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ExportPackage;

namespace MediaFileClassifier.Ui.Tests.Export;

/// <summary>
/// Tests for the export runner's toasts and busy state, the commands that open the dialog (D924), and how failures are
/// worded (E07-S08-T02).
/// </summary>
public sealed class ExportRunnerAndCommandsTests
{
    private static ExportRun Run(ExportFormat format = ExportFormat.Package) =>
        new(format, LibraryPackageOptions.Default, @"D:\Backups\Photos.mfcpkg", 42);

    [Fact]
    public async Task Start_WhenTheJobEndsBeforeItIsRecorded_StillEndsTheRun()
    {
        var bed = new ExportBed();
        bed.Sender.WhileStarting = () => bed.Finish(ProcessingJobState.Completed, ExportBed.Result(items: 3));

        await bed.Runner.StartAsync(Run(), TestContext.Current.CancellationToken);

        Assert.Equal(ExportRunState.Done, bed.Runner.State);
        Assert.Equal(3, bed.Runner.Result!.ItemCount);
    }

    [Fact]
    public async Task Finish_WithTheDialogClosed_ShowsASuccessToastWithShowInFolder()
    {
        var bed = new ExportBed();
        await bed.Runner.StartAsync(Run(), TestContext.Current.CancellationToken);

        bed.Finish(ProcessingJobState.Completed, ExportBed.Result(42, 1_500_000));

        var toast = Assert.Single(bed.Notifications.Sent);
        Assert.Equal($"Metadata exported: 42 items, {Format.FileSize(1_500_000)}", toast.Message);
        Assert.Equal(NotificationSeverity.Success, toast.Severity);
        Assert.True(toast.AlwaysShow);
        Assert.Equal(NotificationAction.ShowFile("Show in folder", bed.Runner.Run!.DestinationPath), toast.Action);
        Assert.True(toast.IsKept);
    }

    [Fact]
    public async Task Fail_WithTheDialogClosed_ShowsAnErrorToastThatStaysAndOpensTheDetails()
    {
        var bed = new ExportBed();
        await bed.Runner.StartAsync(Run(), TestContext.Current.CancellationToken);

        bed.Finish(ProcessingJobState.Failed, error: "Access to the path 'D:\\x' is denied.");

        var toast = Assert.Single(bed.Notifications.Sent);
        Assert.Equal("Couldn't export metadata. The app can't write to that folder. Pick another place.", toast.Message);
        Assert.Equal(NotificationSeverity.Error, toast.Severity);
        Assert.True(toast.Sticky);
        Assert.Equal(new NotificationAction("Show details", ExportMetadataCommands.ShowDetails), toast.Action);
        Assert.Equal(ExportRunState.Failed, bed.Runner.State);
    }

    [Fact]
    public async Task Finish_WithTheDialogOpen_IsAlreadySeen_AndCancelIsSilent()
    {
        var bed = new ExportBed();
        bed.Runner.IsDialogOpen = true;
        await bed.Runner.StartAsync(Run(), TestContext.Current.CancellationToken);
        bed.Finish(ProcessingJobState.Completed, ExportBed.Result());
        bed.Runner.Acknowledge();
        bed.Runner.IsDialogOpen = false;
        await bed.Runner.StartAsync(Run(), TestContext.Current.CancellationToken);

        bed.Jobs.Finish(new JobFinishedEventArgs(new JobProgress(bed.Sender.JobId, PackageExportJobs.Job, "x", [], null), ProcessingJobState.Cancelled));

        var seen = Assert.Single(bed.Notifications.Sent);
        Assert.True(seen.IsSeen);
        Assert.True(seen.IsKept);
        Assert.Equal(ExportRunState.Cancelled, bed.Runner.State);
    }

    [Fact]
    public async Task Finish_OfAnotherJob_IsIgnored()
    {
        var bed = new ExportBed();
        await bed.Runner.StartAsync(Run(), TestContext.Current.CancellationToken);

        bed.Jobs.Finish(new JobFinishedEventArgs(new JobProgress(Id<ProcessingJob>.New(), "import", "Import", [], null), ProcessingJobState.Completed));

        Assert.Equal(ExportRunState.Running, bed.Runner.State);
        Assert.Empty(bed.Notifications.Sent);
    }

    [Fact]
    public async Task Start_WhileRunning_IsBusyAndSendsNothing()
    {
        var bed = new ExportBed();
        await bed.Runner.StartAsync(Run(), TestContext.Current.CancellationToken);

        var outcome = await bed.Runner.StartAsync(Run(), TestContext.Current.CancellationToken);

        Assert.Equal(ExportPackageOutcome.Busy, outcome);
        Assert.Single(bed.Sender.Started);
    }

    [Fact]
    public async Task TimeLeft_FollowsTheProgressAndTheClock()
    {
        var bed = new ExportBed();
        await bed.Runner.StartAsync(Run(), TestContext.Current.CancellationToken);
        Assert.Null(bed.Runner.TimeLeft);

        bed.Clock.Advance(TimeSpan.FromSeconds(10));
        bed.Exports.Report(new LibraryPackageProgress(10, 40));

        Assert.Equal(TimeSpan.FromSeconds(30), bed.Runner.TimeLeft);
    }

    [Theory]
    [InlineData("There is not enough space on the disk.", ExportFailure.Disk)]
    [InlineData("Access to the path 'D:\\x.tmp' is denied.", ExportFailure.Write)]
    [InlineData("Could not find a part of the path 'E:\\x'.", ExportFailure.Gone)]
    [InlineData("The library was closed.", ExportFailure.Closed)]
    [InlineData("boom", ExportFailure.Other)]
    [InlineData(null, ExportFailure.Other)]
    public void Classify_SortsTheErrorIntoTheShortListOfReasons(string? message, ExportFailure expected)
    {
        Assert.Equal(expected, ExportFailures.Classify(message));
        Assert.Equal(expected is ExportFailure.Disk or ExportFailure.Write or ExportFailure.Gone, ExportFailures.OffersAnotherPlace(expected));
    }

    [Fact]
    public void Commands_WithNoLibraryOpen_AreDisabledWithTheReason()
    {
        var test = new CommandBed(open: false);

        var command = test.Registry[ExportMetadataCommands.ExportMetadata];
        command.Refresh();

        Assert.False(command.IsEnabled);
        Assert.Equal("Open a library first.", command.DisabledReason);
    }

    [Fact]
    public async Task Commands_WhileAnExportRuns_AreDisabledWithTheReason()
    {
        var test = new CommandBed();
        await test.Bed.Runner.StartAsync(Run(), TestContext.Current.CancellationToken);

        foreach (var id in new[] { ExportMetadataCommands.ExportMetadata, ExportMetadataCommands.ExportSelection })
        {
            var command = test.Registry[id];
            command.Refresh();
            Assert.False(command.IsEnabled);
            Assert.Equal("An export is already running.", command.DisabledReason);
        }

        test.Bed.Finish(ProcessingJobState.Completed, ExportBed.Result());
        var library = test.Registry[ExportMetadataCommands.ExportMetadata];
        library.Refresh();
        Assert.True(library.IsEnabled);
    }

    [Fact]
    public async Task ExportMetadata_OpensTheLibraryScope_AndOffersTheSelection()
    {
        var test = new CommandBed();
        await test.Selection.ApplyAsync(0, SelectionGesture.Replace);
        await test.Selection.ApplyAsync(1, SelectionGesture.Range);

        await test.Registry[ExportMetadataCommands.ExportMetadata].ExecuteAsync();

        var preset = Assert.Single(test.Dialog.Opened);
        Assert.Equal(PackageScope.Library, preset.Scope);
        Assert.Equal(test.Source.Ids.Take(2), preset.ItemIds);
    }

    [Fact]
    public async Task ExportSelection_OpensTheSelectionScope_AndAppliesOnlyWithASelection()
    {
        var test = new CommandBed();
        Assert.False(test.Registry[ExportMetadataCommands.ExportSelection].IsApplicable);
        await test.Selection.ApplyAsync(2, SelectionGesture.Replace);

        await test.Registry[ExportMetadataCommands.ExportSelection].ExecuteAsync();

        var preset = Assert.Single(test.Dialog.Opened);
        Assert.Equal(PackageScope.Selection, preset.Scope);
        Assert.Equal([test.Source.Ids[2]], preset.ItemIds);
    }

    [Fact]
    public async Task ShowDetails_OpensTheDialog()
    {
        var test = new CommandBed();

        await test.Registry[ExportMetadataCommands.ShowDetails].ExecuteAsync();

        Assert.Single(test.Dialog.Opened);
    }

    private sealed class CommandBed
    {
        public CommandBed(bool open = true)
        {
            Bed = new ExportBed();
            Source = new FakeResultSource(5);
            Selection = new SelectionModel(() => Source);
            Selection.KnownId = index => index >= 0 && index < Source.Ids.Count ? Source.Ids[index] : null;
            Selection.Reset(5);
            var sender = new SelectionSender(Source);
            var commands = new ExportMetadataCommands(Selection, sender, Dialog, Bed.Runner, Localizer.Current, new FakeBrowserSession(open));
            Registry = new CommandRegistry([commands], Localizer.Current, new MediaFileClassifier.Ui.Tests.Commands.FakeCapabilityGate());
        }

        public ExportBed Bed { get; }

        public FakeResultSource Source { get; }

        public SelectionModel Selection { get; }

        public RecordingDialog Dialog { get; } = new();

        public CommandRegistry Registry { get; }
    }

    private sealed class RecordingDialog : IExportMetadataDialog
    {
        public List<ExportPreset> Opened { get; } = [];

        public Task ShowAsync(ExportPreset preset)
        {
            Opened.Add(preset);
            return Task.CompletedTask;
        }
    }

    private sealed class SelectionSender(FakeResultSource source) : MediaFileClassifier.Testing.UseCases.FakeSender
    {
        protected override object? Handle(object request) => request switch
        {
            ResolveItemSelectionQuery query => (IReadOnlyList<Id<MediaItem>>)[.. source.Ids.Where(query.Selection.Contains)],
            _ => throw new NotSupportedException(request.GetType().Name),
        };
    }
}
