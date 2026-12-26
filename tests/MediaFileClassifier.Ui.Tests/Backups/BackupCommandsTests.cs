using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Import;
using MediaFileClassifier.Ui.Maintenance;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;

namespace MediaFileClassifier.Ui.Tests.Backups;

/// <summary>
/// The Library menu's backup commands: when they are disabled and why.
/// </summary>
public sealed class BackupCommandsTests
{
    private readonly BackupBed bed = new();
    private readonly MaintenanceRunner maintenance = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task WithoutALibrary_BothSayWhy() => TestApp.RunAsync(() =>
    {
        var registry = Registry();

        Assert.Equal("Open a library first.", registry[BackupCommands.BackUp].DisabledReason);
        Assert.Equal("Open a library first.", registry[BackupCommands.Restore].DisabledReason);
    });

    [Fact]
    public Task Execute_OpensTheWindows() => TestApp.RunAsync(async () =>
    {
        await bed.OpenAsync();
        var registry = Registry();

        await registry[BackupCommands.BackUp].ExecuteAsync();
        await registry[BackupCommands.Restore].ExecuteAsync();

        Assert.Equal(["back-up", "restore"], bed.Dialogs.Shown);
    });

    [Fact]
    public Task WhileAnotherTaskRuns_OnlyBackingUpWaits_UnlessABackupRuns() => TestApp.RunAsync(async () =>
    {
        await bed.OpenAsync();
        var registry = Registry();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = maintenance.RunAsync(MaintenanceTask.CheckIntegrity, async (_, token) =>
        {
            await release.Task.WaitAsync(token);
            return true;
        });
        registry[BackupCommands.BackUp].Refresh();
        registry[BackupCommands.Restore].Refresh();

        Assert.Equal("Another library task is running", registry[BackupCommands.BackUp].DisabledReason);
        Assert.True(registry[BackupCommands.Restore].IsEnabled);

        // The command opens the window of the running backup.
        _ = bed.Runner.StartAsync("Photos", BackupBed.Folder, false);
        registry[BackupCommands.BackUp].Refresh();
        Assert.True(registry[BackupCommands.BackUp].IsEnabled);

        release.SetResult();
        await task;
    });

    [Fact]
    public Task WhileAnImportRuns_BothWait() => TestApp.RunAsync(async () =>
    {
        await bed.OpenAsync();
        var jobId = Id<ProcessingJob>.New();
        bed.Sender.Answer = _ => new ImportPackageResult(ImportPackageOutcome.Started, jobId);
        var imports = new MetadataImportRunner(
            bed.Sender,
            new PackageImports(),
            bed.Notifications,
            bed.Localizer,
            post: action => action(),
            unfinished: () => Task.FromResult<IReadOnlyList<(Id<ProcessingJob> Id, string Type)>>([(jobId, PackageImportJobs.Job)]));
        var registry = Registry(imports);

        await imports.StartAsync("package.mfcpkg", Token);
        Assert.Equal(ImportRunState.Running, imports.State);
        await TestWait.UntilAsync(() => !registry[BackupCommands.Restore].IsEnabled, () => "Restore stays enabled");

        Assert.Equal("Wait until the metadata import is done", registry[BackupCommands.BackUp].DisabledReason);
        Assert.Equal("Wait until the metadata import is done", registry[BackupCommands.Restore].DisabledReason);
    });

    private CommandRegistry Registry(MetadataImportRunner? imports = null)
    {
        var commands = new BackupCommands(bed.Session, bed.Runner, bed.Dialogs, bed.Localizer, imports, maintenance);
        return new CommandRegistry([commands], bed.Localizer, new FakeCapabilityGate());
    }
}
