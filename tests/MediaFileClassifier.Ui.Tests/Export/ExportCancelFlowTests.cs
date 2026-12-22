using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Jobs;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Export;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ExportPackage;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Export;

/// <summary>
/// A cancelled export through the real job system and a real library (MFC-1191): the runner ends in Cancelled, and the
/// next export starts.
/// </summary>
public sealed class ExportCancelFlowTests : IAsyncDisposable
{
    private readonly TestServices app = TestServices.Build(
        fullStack: true,
        configure: services => services.AddSingleton<IJobProgress>(provider => provider.GetRequiredService<JobProgressTracker>()));

    private readonly ManualResetEventSlim release = new(false);
    private IOpenLibrary? library;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CancelWhileRunning_EndsInCancelled_AndANewExportStarts()
    {
        var runner = await StartRunnerAsync(holdTheWriter: true);
        Assert.Equal(ExportPackageOutcome.Started, await runner.StartAsync(Run(), Token));
        await TestWait.UntilAsync(() => Volatile.Read(ref writerReached) == 1, () => "the writer reported its first progress");

        await CancelAsync(runner);

        await TestWait.UntilAsync(() => runner.State == ExportRunState.Cancelled, () => $"the runner is Cancelled; it's {runner.State}");
        release.Set();
        Assert.Equal(ExportPackageOutcome.Started, await runner.StartAsync(Run(), Token));
    }

    [Fact]
    public async Task CancelWhileQueued_EndsInCancelled_AndANewExportStarts()
    {
        var runner = await StartRunnerAsync(holdTheWriter: false);
        app.Services.GetRequiredService<IJobSystem>().Current!.Pause();
        Assert.Equal(ExportPackageOutcome.Started, await runner.StartAsync(Run(), Token));

        await CancelAsync(runner);

        await TestWait.UntilAsync(() => runner.State == ExportRunState.Cancelled, () => $"the runner is Cancelled; it's {runner.State}");
        app.Services.GetRequiredService<IJobSystem>().Current!.Resume();
        Assert.Equal(ExportPackageOutcome.Started, await runner.StartAsync(Run(), Token));
    }

    [Fact]
    public async Task CancelWhilePaused_EndsInCancelled_AndANewExportStarts()
    {
        var runner = await StartRunnerAsync(holdTheWriter: false);
        var scheduler = app.Services.GetRequiredService<IJobSystem>().Current!;
        scheduler.Pause();
        Assert.Equal(ExportPackageOutcome.Started, await runner.StartAsync(Run(), Token));
        var jobId = (await scheduler.Library.Jobs.GetUnfinishedJobsAsync(Token)).Single().Id;
        Assert.True(await scheduler.PauseJobAsync(jobId, Token));
        scheduler.Resume();

        await CancelAsync(runner);

        await TestWait.UntilAsync(() => runner.State == ExportRunState.Cancelled, () => $"the runner is Cancelled; it's {runner.State}");
        Assert.Equal(ExportPackageOutcome.Started, await runner.StartAsync(Run(), Token));
    }

    public async ValueTask DisposeAsync()
    {
        release.Set();
        await app.Services.GetRequiredService<IJobSystem>().StopAsync();
        if (library is not null)
        {
            await library.DisposeAsync();
        }

        release.Dispose();
        await app.DisposeAsync();
    }

    private int writerReached;

    private async Task<MetadataExportRunner> StartRunnerAsync(bool holdTheWriter)
    {
        library = await app.Services.GetRequiredService<ILibraryStore>().CreateAsync(app.Root, "Photos", Token);
        await app.Services.GetRequiredService<IJobSystem>().StartAsync(library, Token);
        var exports = app.Services.GetRequiredService<PackageExports>();
        if (holdTheWriter)
        {
            // The writer reports its first progress on its own thread, so a handler that waits holds the export running.
            exports.Changed += (_, _) =>
            {
                Interlocked.Exchange(ref writerReached, 1);
                release.Wait();
            };
        }

        var runner = new MetadataExportRunner(
            app.Services.GetRequiredService<ISender>(),
            exports,
            new RecordingNotifications(),
            Localizer.Current,
            new RecordingPlatform(),
            app.Services.GetRequiredService<IJobProgress>(),
            app.Services.GetRequiredService<IJobSystem>(),
            post: action => action());
        runner.Start();
        return runner;
    }

    // The writer sits in the held handler until released, so cancelling doesn't wait for it.
    private async Task CancelAsync(MetadataExportRunner runner)
    {
        var cancelling = runner.CancelAsync();
        release.Set();
        await cancelling;
    }

    private ExportRun Run() => new(ExportFormat.Package, LibraryPackageOptions.Default, Path.Combine(app.Root, "Photos.mfcpkg"), 0);
}
