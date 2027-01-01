using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Testing.Platform;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Activity;
using MediaFileClassifier.Ui.Import;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.Ui.Tests.Export;
using MediaFileClassifier.Ui.ViewModels.Import;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPreview;
using MediatR;

namespace MediaFileClassifier.Ui.Tests.Import;

/// <summary>
/// Tests for the import dialog (<see cref="ImportMetadataViewModel"/>) and the runner that follows the job.
/// </summary>
public sealed class ImportMetadataViewModelTests
{
    private const string Package = @"D:\Backups\Photos.mfcpkg";
    private readonly Bed bed = new();

    [Theory]
    [InlineData(null)]
    [InlineData(PackageImportStage.Backup)]
    [InlineData(PackageImportStage.Reading)]
    [InlineData(PackageImportStage.Matching)]
    [InlineData(PackageImportStage.Merging)]
    public Task Cancel_InAnyStage_LeavesTheImportingStateAndAllowsANewImport(PackageImportStage? stage) => TestApp.RunAsync(async () =>
    {
        using var dialog = await bed.StartAsync();
        if (stage is { } current)
        {
            bed.Imports.Report(new PackageImportProgress(current, 1, 2));
        }

        await dialog.CancelImportCommand.ExecuteAsync(null);

        Assert.Equal(ImportDialogState.Cancelled, dialog.State);
        Assert.Equal([bed.JobIds[0]], bed.JobSystem.Cancelled);
        bed.Imports.Report(null); // The cancelled stage unwinds after the fact.
        Assert.Equal(ImportDialogState.Cancelled, dialog.State);
        Assert.Equal(ImportPackageOutcome.Started, (await bed.Runner.StartAsync(Package, TestContext.Current.CancellationToken)).Outcome);
        Assert.Equal(ImportRunState.Running, bed.Runner.State);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task JobCancelledElsewhere_IsSeenWithoutAFinishedEvent(bool running) => TestApp.RunAsync(async () =>
    {
        using var dialog = await bed.StartAsync();
        if (running)
        {
            bed.Imports.Report(new PackageImportProgress(PackageImportStage.Merging, 1, 2));
        }

        bed.Unfinished.Clear();
        if (running)
        {
            bed.Imports.Report(null);
        }
        else
        {
            bed.Jobs.Set(bed.Jobs.Current);
        }

        Assert.Equal(ImportDialogState.Cancelled, dialog.State);
        Assert.Empty(bed.Notifications.Sent);
    });

    [Fact]
    public Task PausedJob_StaysImporting_AndFinishingCantBeCancelled() => TestApp.RunAsync(async () =>
    {
        using var dialog = await bed.StartAsync();

        bed.Imports.Report(null);
        Assert.Equal(ImportDialogState.Importing, dialog.State);
        Assert.True(dialog.CanCancelImport);

        bed.Imports.Report(new PackageImportProgress(PackageImportStage.Finishing));
        Assert.False(dialog.CanCancelImport);
    });

    [Theory]
    [InlineData(false, ImportRunState.Running)]
    [InlineData(true, ImportRunState.Done)]
    public Task ResumedImport_IsFollowed_AlsoWhenItEndsDuringTheLookup(bool endsDuringLookup, ImportRunState expected) => TestApp.RunAsync(() =>
    {
        bed.Runner.Start();
        bed.Unfinished.Add((Id<ProcessingJob>.New(), PackageImportJobs.Job));
        if (endsDuringLookup)
        {
            var once = false;
            bed.OnLookup = () =>
            {
                if (!once)
                {
                    once = true;
                    bed.Imports.End(Guid.NewGuid(), new PackageImportOutcome(Package, new PackageImportResult(Guid.NewGuid(), 1, 0, 0, 0)));
                }
            };
        }

        bed.Imports.Report(new PackageImportProgress(PackageImportStage.Backup));

        Assert.Equal(expected, bed.Runner.State);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Finished_WithTheDialogOpen_IsAlreadySeen() => TestApp.RunAsync(async () =>
    {
        using var dialog = await bed.StartAsync();

        bed.Finish(new PackageImportOutcome(Package, new PackageImportResult(Guid.NewGuid(), 5, 0, 1, 0)));

        Assert.True(Assert.Single(bed.Notifications.Sent).IsSeen);
    });

    [Theory]
    [InlineData(0, 0, NotificationSeverity.Success, false)]
    [InlineData(2, 0, NotificationSeverity.Warning, true)]
    [InlineData(0, 3, NotificationSeverity.Warning, true)]
    public Task Finished_WithTheDialogClosed_ShowsAToast(int review, int conflicts, NotificationSeverity severity, bool sticky) => TestApp.RunAsync(async () =>
    {
        var dialog = await bed.StartAsync();
        dialog.WindowClosed();

        bed.Finish(new PackageImportOutcome(Package, new PackageImportResult(Guid.NewGuid(), 5, review, 1, conflicts)));

        var toast = Assert.Single(bed.Notifications.Sent);
        Assert.Equal(severity, toast.Severity);
        Assert.Equal(sticky, toast.Sticky);
        Assert.Null(toast.Action); // No report page is connected.
        Assert.Equal(ImportRunState.Done, bed.Runner.State);
    });

    [Theory]
    [InlineData(PackageImportFailure.BackupFailed, "Your library is unchanged.", true)]
    [InlineData(PackageImportFailure.PackageUnreadable, "Your library is unchanged.", true)]
    [InlineData(PackageImportFailure.Failed, "Your library is unchanged.", true)]
    [InlineData(PackageImportFailure.ReportNotStored, @"Your library has the imported metadata. The backup from before the import is at D:\b.db.", false)]
    public Task Failed_SaysWhetherTheLibraryChanged(PackageImportFailure failure, string library, bool canRetry) => TestApp.RunAsync(async () =>
    {
        using var dialog = await bed.StartAsync();

        bed.Finish(new PackageImportOutcome(Package, null, failure) { BackupPath = @"D:\b.db" });

        Assert.Equal(ImportDialogState.Failed, dialog.State);
        Assert.Equal(library, dialog.FailureLibraryText);
        Assert.Equal(canRetry, dialog.CanRetryImport);
    });

    [Theory]
    [InlineData(PackageImportFailure.BackupNoSpace, "Not enough free space on D:.")]
    [InlineData(PackageImportFailure.BackupNotWritable, "The backups folder isn't writable.")]
    [InlineData(PackageImportFailure.BackupFailed, "Details are in the log.")]
    public Task Failed_Backup_NamesItsReason(PackageImportFailure failure, string reason) => TestApp.RunAsync(async () =>
    {
        using var dialog = await bed.StartAsync();

        bed.Finish(new PackageImportOutcome(Package, null, failure) { BackupDrive = "D:" });

        Assert.Equal($"The app couldn't make a backup, so it didn't start. {reason}", dialog.FailureText);
        Assert.Equal("Your library is unchanged.", dialog.FailureLibraryText);
        Assert.True(dialog.CanRetryImport);
    });

    [Theory]
    [InlineData(LibraryPackageProblemKind.NotAPackage, true, false, false)]
    [InlineData(LibraryPackageProblemKind.Unreadable, false, true, false)]
    [InlineData(LibraryPackageProblemKind.Damaged, true, false, false)]
    [InlineData(LibraryPackageProblemKind.UnsupportedOlderFormat, false, false, false)]
    public Task Refused_OffersTheButtonsOfItsKind(LibraryPackageProblemKind kind, bool other, bool retry, bool updates) => TestApp.RunAsync(async () =>
    {
        bed.Preview = new ImportPreview(Refusal: new LibraryPackageProblem(kind, "detail"));
        using var dialog = bed.CreateDialog();

        await dialog.InitializeAsync(Package);

        Assert.Equal(ImportDialogState.Refused, dialog.State);
        Assert.NotEmpty(dialog.RefusalText);
        Assert.Equal((other, retry, updates), (dialog.CanChooseOther, dialog.CanRetryCheck, dialog.CanCheckForUpdates));
    });

    [Theory]
    [InlineData(false, "Metadata import: 12 items matched")]
    [InlineData(true, "Metadata import undone")]
    public void ActivityTitle_OfAMetadataImport_SaysWhetherItWasUndone(bool undone, string title)
    {
        var counts = new Dictionary<string, long>
        {
            [ActivityCounts.MetadataImport] = 1,
            [undone ? ActivityCounts.Undone : ActivityCounts.Matched] = undone ? 1 : 12,
        };

        var row = ActivityEvent.Create(ActivityEventType.LibraryImport, ActivitySeverity.Info, DateTimeOffset.UnixEpoch, counts: counts);

        Assert.Equal(title, new ActivityPresentation(Localizer.Current).Title(row));
    }

    [Theory]
    [InlineData(10, 1000, true)]
    [InlineData(0, 1000, false)]
    [InlineData(10, 10, false)]
    public Task Summary_StartNeedsItemsAndRoomForTheBackup(int items, long free, bool canStart) => TestApp.RunAsync(async () =>
    {
        bed.Space.Free = free;
        bed.Preview = Bed.Ready(items);
        using var dialog = bed.CreateDialog();

        await dialog.InitializeAsync(Package);

        Assert.Equal(ImportDialogState.Summary, dialog.State);
        Assert.Equal(canStart, dialog.CanStart);
    });

    [Fact]
    public Task LibrarySwitchedDuringTheLookup_LeavesTheOtherLibraryIdle() => TestApp.RunAsync(() =>
    {
        bed.Runner.Start();
        bed.Unfinished.Add((Id<ProcessingJob>.New(), PackageImportJobs.Job));
        bed.OnLookup = () =>
        {
            bed.OnLookup = null;
            bed.Unfinished.Clear();
            _ = bed.Session.SetCurrentAsync(null);
        };

        bed.Imports.Report(new PackageImportProgress(PackageImportStage.Backup));
        Assert.Equal(1, bed.Session.Switches);
        Assert.Equal(ImportRunState.Idle, bed.Runner.State);
    });

    private sealed class Bed : FakeSender
    {
        public Bed()
        {
            Preview = Ready(10);
            Space.Free = 1000;
            Runner = new MetadataImportRunner(
                this,
                Imports,
                Notifications,
                Localizer.Current,
                Jobs,
                JobSystem,
                Session,
                post: action => action(),
                unfinished: () =>
                {
                    IReadOnlyList<(Id<ProcessingJob> Id, string Type)> jobs = [.. Unfinished];
                    OnLookup?.Invoke();
                    return Task.FromResult(jobs);
                });
        }

        public Action? OnLookup { get; set; }

        public PackageImports Imports { get; } = new();

        public FakeJobProgress Jobs { get; } = new();

        public ExportJobSystem JobSystem { get; } = new();

        public SwitchingSession Session { get; } = new();

        public RecordingNotifications Notifications { get; } = new();

        public FakeDriveSpace Space { get; } = new();

        public MetadataImportRunner Runner { get; }

        public ImportPreview Preview { get; set; }

        public List<(Id<ProcessingJob> Id, string Type)> Unfinished { get; } = [];

        public List<Id<ProcessingJob>> JobIds { get; } = [];

        public static ImportPreview Ready(int items) => new(new ImportPreviewSummary(
            new LibraryPackageSummary("Photos", null, 5, 1, 0, 0, 0),
            LibraryPackageFormat.CurrentVersion,
            WasUpgraded: false,
            IsNewerMinor: false,
            SameLibrary: false,
            "Mine",
            items,
            BackupBytes: 100,
            @"D:\Libraries\Mine\backups",
            []));

        public ImportMetadataViewModel CreateDialog() =>
            new(this, Runner, new FakeFileDialogs(), Space, new FakeTextClipboard(), Localizer.Current);

        public async Task<ImportMetadataViewModel> StartAsync()
        {
            var dialog = CreateDialog();
            await dialog.InitializeAsync(Package);
            await dialog.StartImportCommand.ExecuteAsync(null);
            Assert.Equal(ImportDialogState.Importing, dialog.State);
            return dialog;
        }

        public void Finish(PackageImportOutcome outcome)
        {
            Unfinished.Clear();
            Imports.End(Guid.NewGuid(), outcome);
        }

        public override Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            object answer = request switch
            {
                GetImportPreviewQuery => Preview,
                ImportPackageCommand => Start(),
                _ => throw new NotSupportedException(request.GetType().Name),
            };
            return Task.FromResult((TResponse)answer);
        }

        private ImportPackageResult Start()
        {
            var id = Id<ProcessingJob>.New();
            JobIds.Add(id);
            Unfinished.Add((id, PackageImportJobs.Job));
            return new ImportPackageResult(ImportPackageOutcome.Started, id);
        }
    }

    private sealed class SwitchingSession : ILibrarySession
    {
        public event EventHandler? CurrentChanged;

        public IOpenLibrary? Current => null;

        public int Switches { get; private set; }

        public Task SetCurrentAsync(IOpenLibrary? library)
        {
            Switches++;
            CurrentChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }
}
