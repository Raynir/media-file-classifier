using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Import;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.UseCases.Analysis.AutoAnalyze;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Libraries.OpenLibrary;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Libraries;

/// <summary>
/// Leaving the open library from the UI (E02-S08-T02), and the metadata import that waits in a library opened again
/// (MFC-1204), with the app's own services.
/// </summary>
public sealed class LeaveLibraryTests : IAsyncDisposable
{
    // The batcher's clock never moves, so items wait in it until the library is left, not for 2 s.
    private readonly TestServices app = TestServices.Build(
        fullStack: true,
        configure: services => services.AddSingleton(provider => ActivatorUtilities.CreateInstance<AutoAnalyzeBatcher>(provider, new ManualClock())));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Family => Path.Combine(app.Root, "Family.mfc");

    private string Archive => Path.Combine(app.Root, "Archive.mfc");

    private ISender Sender => app.Services.GetRequiredService<ISender>();

    private ILibrarySession Session => app.Services.GetRequiredService<ILibrarySession>();

    [Fact]
    public async Task Open_WithWorkThatWouldBeLost_AsksFirst_StayKeepsEverything_SwitchStopsIt()
    {
        await CreateBothAsync();
        var asked = new List<LeaveLibraryStatus>();
        var answer = false;
        app.Services.GetRequiredService<LeaveLibraryGuard>().AskAboutLostWork = status =>
        {
            asked.Add(status);
            return Task.FromResult(answer);
        };
        var opener = app.Services.GetRequiredService<LibraryOpener>();
        var backup = app.Services.GetRequiredService<LibraryWorkRegistry>().Begin(Session.Current!, LibraryWorkKind.Backup, Token);
        using var ended = backup.Token.Register(backup.Dispose);

        await opener.OpenAsync(Family);

        Assert.Equal(Archive, Session.Current!.Layout.RootDirectory);
        Assert.False(backup.Token.IsCancellationRequested);
        var status = Assert.Single(asked);
        Assert.Equal("Archive", status.Name);
        Assert.Equal([LibraryWorkKind.Backup], status.LostWork);

        answer = true;
        await opener.OpenAsync(Family);

        Assert.Equal(Family, Session.Current!.Layout.RootDirectory);
        Assert.True(backup.Token.IsCancellationRequested);

        // Nothing is running now, so nothing is asked.
        await opener.OpenAsync(Archive);
        Assert.Equal(2, asked.Count);
        Assert.Equal(Archive, Session.Current!.Layout.RootDirectory);
    }

    [Fact]
    public async Task Open_WhenTheOpenLibraryCantBeRead_StillLeavesIt()
    {
        await CreateBothAsync();

        // Every read of it fails now, as when its drive is gone.
        await Session.Current!.DisposeAsync();

        await app.Services.GetRequiredService<LibraryOpener>().OpenAsync(Family);

        Assert.Equal(Family, Session.Current!.Layout.RootDirectory);
    }

    [Fact]
    public async Task Open_WithItemsAboutToBeQueuedForAnalysis_CountsThemAsContinuing()
    {
        await CreateBothAsync();
        var scheduler = app.Services.GetRequiredService<IJobSystem>().Current!;
        app.Services.GetRequiredService<AutoAnalyzeBatcher>().Add(scheduler, Id<MediaItem>.New());

        var opened = await Sender.Send(new OpenLibraryCommand(Family), Token);

        Assert.Equal(1, opened.Left!.ContinuingItems);
    }

    [Fact]
    public async Task Leave_UnsavedEditsAnsweredWithStay_DoesntAskAboutWork()
    {
        await CreateBothAsync();
        var guard = app.Services.GetRequiredService<LeaveLibraryGuard>();
        guard.AskAboutLostWork = _ => throw new InvalidOperationException("Asked although the user stays.");
        var unsaved = app.Services.GetRequiredService<UnsavedChangesGuard>();
        unsaved.Ask = _ => Task.FromResult(UnsavedChangesChoice.Stay);
        using var editor = unsaved.Register(new DirtyEditor());
        using var backup = app.Services.GetRequiredService<LibraryWorkRegistry>().Begin(Session.Current!, LibraryWorkKind.Backup, Token);

        Assert.False(await guard.ConfirmLeaveAsync());
    }

    [Fact]
    public Task PausedMetadataImport_IsShownAgain_AfterSwitchingAwayAndBack() => TestApp.RunAsync(async () =>
    {
        await CreateBothAsync();
        var jobs = app.Services.GetRequiredService<IJobSystem>();
        var runner = app.Services.GetRequiredService<MetadataImportRunner>();
        runner.Start();
        jobs.Current!.Pause();
        var package = Path.Combine(app.Root, "photos.mfcpack");
        var id = app.Services.GetRequiredService<PackageImports>().Register(package);
        await jobs.Current.EnqueueJobAsync(
            new JobRequest(PackageImportJobs.Job, "Import metadata", JobPriority.UserAction, [new WorkItemRequest(PackageImportJobs.Stage, Payload: id.ToString())]), Token);

        await Sender.Send(new OpenLibraryCommand(Family), Token);
        await TestWait.UntilAsync(() => runner.State == ImportRunState.Idle, () => $"{runner.State}");
        var opened = await Sender.Send(new OpenLibraryCommand(Archive), Token);
        await TestWait.UntilAsync(() => runner.State == ImportRunState.Running, () => $"{runner.State}");

        Assert.Equal(package, runner.PackagePath);
        Assert.Equal(package, opened.WaitingImport!.PackagePath);
        Assert.Equal("Family", opened.Left!.Name);
        await runner.CancelAsync();
        Assert.Equal(ImportRunState.Cancelled, runner.State);
    });

    public ValueTask DisposeAsync() => app.DisposeAsync();

    // Archive is the open one.
    private async Task CreateBothAsync()
    {
        await Sender.Send(new CreateLibraryCommand("Family", app.Root), Token);
        var created = await Sender.Send(new CreateLibraryCommand("Archive", app.Root), Token);
        Assert.Equal("Family", created.Left!.Name);
    }

    private sealed class DirtyEditor : IStagedEditor
    {
        public string Description => "Beach";

        public bool HasUnsavedChanges => true;

        public Task<bool> SaveAsync() => Task.FromResult(false);

        public void Discard()
        {
        }
    }
}
