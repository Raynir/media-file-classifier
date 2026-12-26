using Avalonia.Controls;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Testing.Libraries;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Import;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.Import;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediaFileClassifier.UseCases.Libraries.CreateLibraryBackup;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Shell;

/// <summary>
/// Closing the app while a metadata import is being undone (MFC-1214): the undo closes and reopens the library itself,
/// and the Undo import window stays over the main one.
/// </summary>
public sealed class QuitDuringUndoImportTests : IAsyncDisposable
{
    private readonly ManualResetEventSlim gate = new();
    private readonly TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly RecordingBlocker blocker = new();
    private readonly TestServices app;

    public QuitDuringUndoImportTests()
    {
        app = TestServices.Build(fullStack: true, configure: services =>
        {
            services.AddSingleton<IShutdownBlocker>(blocker);

            // Holds the undo between closing the library and replacing its database.
            var real = services.Last(descriptor => descriptor.ServiceType == typeof(ILibraryStore));
            services.AddSingleton<ILibraryStore>(provider => HeldLibrary.Intercept<ILibraryStore>.Wrap(
                (ILibraryStore)(real.ImplementationInstance ?? real.ImplementationFactory?.Invoke(provider) ?? ActivatorUtilities.CreateInstance(provider, real.ImplementationType!)),
                (method, args) =>
                {
                    if (method.Name == nameof(ILibraryStore.ReplaceDatabaseAsync))
                    {
                        reached.TrySetResult();
                        gate.Wait(TestWait.DefaultTimeout);
                    }

                    return args;
                }));
        });
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ILibrarySession Session => app.Services.GetRequiredService<ILibrarySession>();

    [Fact]
    public Task Close_DuringAnUndoImport_WaitsForIt_AndSaysWhy() => TestApp.RunAsync(async () =>
    {
        var sender = app.Services.GetRequiredService<ISender>();
        await sender.Send(new CreateLibraryCommand("Family", app.Root), Token);
        var library = Session.Current!;
        var now = app.Services.GetRequiredService<TimeProvider>().GetUtcNow();
        var backup = await sender.Send(new CreateLibraryBackupCommand(), Token);
        await library.ImportReport.ReplaceAsync(
            new PackageImportReport(
                new PackageImport
                {
                    Id = Guid.CreateVersion7(),
                    PackageName = "Photos.mfcpkg",
                    PackageSize = 1234,
                    PackageCreatedAt = now.AddDays(-1),
                    StartedAt = now,
                    FinishedAt = now,
                    Summary = new PackageImportSummary(),
                    BackupFileName = Path.GetFileName(backup.Backup!.Path),
                },
                [],
                [],
                []),
            Token);
        var window = new Window();
        var closed = false;
        window.Closed += (_, _) => closed = true;
        app.Services.GetRequiredService<QuitGuard>().Attach(window);
        window.Show();
        var shown = ((UndoImportDialog)app.Services.GetRequiredService<IUndoImportDialog>()).ShowOverAsync(window);
        var dialog = Assert.Single(window.OwnedWindows);
        var viewModel = (UndoImportViewModel)dialog.Content!;
        await TestWait.UntilAsync(() => viewModel.State == UndoDialogState.Confirm, () => $"not ready: {viewModel.State}");

        var undoing = viewModel.UndoCommand.ExecuteAsync(null);
        await TestWait.UntilAsync(() => reached.Task.IsCompleted, () => $"the undo didn't get to replacing the database: {viewModel.State} {undoing.IsCompleted}");
        window.Close();

        await TestWait.UntilAsync(() => window.OwnedWindows.Any(owned => owned.Content is QuitUndoViewModel), () => "the waiting dialog didn't open");
        Assert.Equal("Finishing an undo", blocker.Reason);
        Assert.True(dialog.IsVisible);
        Assert.False(closed);

        gate.Set();
        await undoing.WaitAsync(TestWait.DefaultTimeout, Token);
        await TestWait.UntilAsync(() => closed, () => "the window didn't close");
        await shown.WaitAsync(TestWait.DefaultTimeout, Token);

        // The restored library was opened again, and the report the backup is older than is gone.
        Assert.Null(await Session.Current!.ImportReport.GetAsync(Token));
    });

    public async ValueTask DisposeAsync()
    {
        gate.Set();
        await app.DisposeAsync();
        gate.Dispose();
    }

    private sealed class RecordingBlocker : IShutdownBlocker
    {
        public string? Reason { get; private set; }

        public IDisposable Block(nint window, string reason)
        {
            Reason = reason;
            return new MemoryStream();
        }
    }
}
