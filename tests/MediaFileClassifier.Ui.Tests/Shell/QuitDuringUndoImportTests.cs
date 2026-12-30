using Avalonia.Controls;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Libraries;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Import;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Shell.Tray;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.Import;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediaFileClassifier.UseCases.Libraries.CreateLibraryBackup;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.LibraryPackages.UndoImport;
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
    private readonly TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TestServices app;
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource registering = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool holdStart;
    private bool holdResult;

    public QuitDuringUndoImportTests()
    {
        app = TestServices.Build(fullStack: true, configure: services =>
        {
            services.AddSingleton<IShutdownBlocker>(blocker);
            services.AddSingleton<ITrayIcon>(new FakeTrayIcon());

            // Can hold the dialog in Restoring before the undo has registered, or after it has ended (MFC-1241).
            services.AddSingleton<IPipelineBehavior<UndoPackageImportCommand, UndoPackageImportResult>>(new HeldResult(
                async () =>
                {
                    if (holdStart)
                    {
                        started.TrySetResult();
                        await registering.Task.WaitAsync(TestWait.DefaultTimeout);
                    }
                },
                async () =>
                {
                    if (holdResult)
                    {
                        ended.TrySetResult();
                        await released.Task.WaitAsync(TestWait.DefaultTimeout);
                    }
                }));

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
        var (window, dialog, viewModel, shown) = await OpenDialogAsync();
        CloseWindowSetting(CloseWindowBehavior.Quit);
        var closed = false;
        window.Closed += (_, _) => closed = true;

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

    [Fact]
    public Task Close_AfterTheUndoHasEnded_BeforeTheDialogHasSeenIt_ClosesTheApp() => TestApp.RunAsync(async () =>
    {
        holdResult = true;
        var (window, _, viewModel, shown) = await OpenDialogAsync();
        CloseWindowSetting(CloseWindowBehavior.Quit);
        var closed = false;
        window.Closed += (_, _) => closed = true;
        var undoing = viewModel.UndoCommand.ExecuteAsync(null);
        await TestWait.UntilAsync(() => reached.Task.IsCompleted, () => $"the undo didn't get to replacing the database: {viewModel.State}");
        window.Close();
        await TestWait.UntilAsync(() => window.OwnedWindows.Any(owned => owned.Content is QuitUndoViewModel), () => "the waiting dialog didn't open");

        gate.Set();
        await ended.Task.WaitAsync(TestWait.DefaultTimeout, Token);
        await TestWait.UntilAsync(() => closed, () => $"the window didn't close: {viewModel.State}");

        Assert.True(viewModel.IsRestoring);
        released.SetResult();
        await undoing.WaitAsync(TestWait.DefaultTimeout, Token);
        await shown.WaitAsync(TestWait.DefaultTimeout, Token);
    });

    [Fact]
    public Task Close_DuringAnUndoImport_WithAsk_AndQuit_WaitsForIt() => TestApp.RunAsync(async () =>
    {
        var (window, dialog, viewModel, shown) = await OpenDialogAsync();
        var closed = false;
        window.Closed += (_, _) => closed = true;
        var undoing = viewModel.UndoCommand.ExecuteAsync(null);
        await TestWait.UntilAsync(() => reached.Task.IsCompleted, () => $"the undo didn't get to replacing the database: {viewModel.State}");
        window.Close();
        var question = await QuestionAsync(window);
        Assert.Contains("An undo is running.", question.Message, StringComparison.Ordinal);

        question.Answer(CloseAnswer.Quit);

        await TestWait.UntilAsync(() => window.OwnedWindows.Any(owned => owned.Content is QuitUndoViewModel), () => "the waiting dialog didn't open");
        Assert.True(dialog.IsVisible);
        Assert.False(closed);
        gate.Set();
        await undoing.WaitAsync(TestWait.DefaultTimeout, Token);
        await TestWait.UntilAsync(() => closed, () => "the window didn't close");
        await shown.WaitAsync(TestWait.DefaultTimeout, Token);
    });

    // The Undo import window can't be closed half-way, so the main window can't hide either.
    [Theory]
    [InlineData(CloseAnswer.KeepRunning)]
    [InlineData(CloseAnswer.Cancel)]
    public Task Close_DuringAnUndoImport_WithAsk_AndAnotherAnswer_KeepsBothWindows(CloseAnswer answer) => TestApp.RunAsync(async () =>
    {
        var (window, dialog, viewModel, shown) = await OpenDialogAsync();
        var closed = false;
        window.Closed += (_, _) => closed = true;
        var undoing = viewModel.UndoCommand.ExecuteAsync(null);
        await TestWait.UntilAsync(() => reached.Task.IsCompleted, () => $"the undo didn't get to replacing the database: {viewModel.State}");
        window.Close();

        (await QuestionAsync(window)).Answer(answer);

        await TestWait.UntilAsync(() => window.OwnedWindows.Count == 1, () => "the question didn't close");
        Assert.True(window.IsVisible);
        Assert.True(dialog.IsVisible);
        gate.Set();
        await undoing.WaitAsync(TestWait.DefaultTimeout, Token);
        Assert.False(viewModel.IsRestoring);
        Assert.True(window.IsVisible);
        Assert.False(closed);
        dialog.Close();
        await shown.WaitAsync(TestWait.DefaultTimeout, Token);

        // The refused hiding left nothing behind: the app still closes.
        window.Close();
        await TestWait.UntilAsync(() => closed, () => "the window didn't close");
    });

    [Fact]
    public Task Close_WithAsk_WhenTheUndoEndsBeforeTheAnswer_AndTheDialogHasNotSeenIt_ClosesTheApp() => TestApp.RunAsync(async () =>
    {
        holdResult = true;
        var (window, _, viewModel, shown) = await OpenDialogAsync();
        var closed = false;
        window.Closed += (_, _) => closed = true;
        var undoing = viewModel.UndoCommand.ExecuteAsync(null);
        await TestWait.UntilAsync(() => reached.Task.IsCompleted, () => $"the undo didn't get to replacing the database: {viewModel.State}");
        window.Close();
        var question = await QuestionAsync(window);
        gate.Set();
        await ended.Task.WaitAsync(TestWait.DefaultTimeout, Token);
        Assert.False(closed);

        question.Answer(CloseAnswer.Quit);

        await TestWait.UntilAsync(() => closed, () => $"the window didn't close: {viewModel.State}");
        Assert.True(viewModel.IsRestoring);
        released.SetResult();
        await undoing.WaitAsync(TestWait.DefaultTimeout, Token);
        await shown.WaitAsync(TestWait.DefaultTimeout, Token);
    });

    [Fact]
    public Task CloseTheApp_AfterTheUndoHasEnded_WithNothingToWaitFor_ClosesIt() => TestApp.RunAsync(async () =>
    {
        holdResult = true;
        gate.Set();
        var (window, dialog, viewModel, shown) = await OpenDialogAsync();
        var closed = false;
        window.Closed += (_, _) => closed = true;
        var undoing = viewModel.UndoCommand.ExecuteAsync(null);
        await TestWait.UntilAsync(() => ended.Task.IsCompleted, () => $"the undo didn't end: {viewModel.State}");

        // The dialog itself still can't be closed while it shows the progress bar.
        dialog.Close();
        Assert.True(dialog.IsVisible);
        window.Close();

        await TestWait.UntilAsync(() => closed, () => $"the window didn't close: {viewModel.State}");
        Assert.True(viewModel.IsRestoring);
        released.SetResult();
        await undoing.WaitAsync(TestWait.DefaultTimeout, Token);
        await shown.WaitAsync(TestWait.DefaultTimeout, Token);
    });

    [Fact]
    public Task Close_BeforeTheUndoHasRegistered_IsRefused() => TestApp.RunAsync(async () =>
    {
        holdStart = true;
        gate.Set();
        var (window, dialog, viewModel, shown) = await OpenDialogAsync();
        var closed = false;
        window.Closed += (_, _) => closed = true;
        var undoing = viewModel.UndoCommand.ExecuteAsync(null);
        await TestWait.UntilAsync(() => started.Task.IsCompleted, () => $"the undo didn't start: {viewModel.State}");

        dialog.Close();
        window.Close();

        Assert.True(dialog.IsVisible);
        Assert.False(closed);
        registering.SetResult();
        await undoing.WaitAsync(TestWait.DefaultTimeout, Token);
        await shown.WaitAsync(TestWait.DefaultTimeout, Token);
    });

    [Fact]
    public Task CloseTheApp_ForAnUndoAskedForWhileQuitting_ClosesIt() => TestApp.RunAsync(async () =>
    {
        holdStart = true;
        var (window, _, viewModel, shown) = await OpenDialogAsync();
        var closed = false;
        window.Closed += (_, _) => closed = true;

        // What the quit guard does once a quit is confirmed; its jobs can still be stopping when Undo is pressed.
        await app.Services.GetRequiredService<LibraryWorkRegistry>().FinishUndosAsync();
        var undoing = viewModel.UndoCommand.ExecuteAsync(null);
        await TestWait.UntilAsync(() => started.Task.IsCompleted, () => $"the undo didn't start: {viewModel.State}");
        window.Close();

        await TestWait.UntilAsync(() => closed, () => $"the window didn't close: {viewModel.State}");
        Assert.True(viewModel.IsRestoring);
        registering.SetResult();
        await undoing.WaitAsync(TestWait.DefaultTimeout, Token);
        await shown.WaitAsync(TestWait.DefaultTimeout, Token);
    });

    public async ValueTask DisposeAsync()
    {
        gate.Set();
        registering.TrySetResult();
        released.TrySetResult();
        await app.DisposeAsync();
        gate.Dispose();
    }

    private static async Task<CloseQuestionViewModel> QuestionAsync(Window owner)
    {
        CloseQuestionViewModel? Question() => owner.OwnedWindows.Select(owned => owned.Content).OfType<CloseQuestionViewModel>().FirstOrDefault();
        await TestWait.UntilAsync(() => Question() is not null, () => "the question didn't open");
        return Question()!;
    }

    private void CloseWindowSetting(CloseWindowBehavior behavior) =>
        app.Services.GetRequiredService<ISettingsStore>().SetValue(KnownSettings.CloseWindow, behavior);

    private async Task<(Window Window, Window Dialog, UndoImportViewModel ViewModel, Task Shown)> OpenDialogAsync()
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
        app.Services.GetRequiredService<QuitGuard>().Attach(window);
        window.Show();
        var shown = ((UndoImportDialog)app.Services.GetRequiredService<IUndoImportDialog>()).ShowOverAsync(window);
        var dialog = Assert.Single(window.OwnedWindows);
        var viewModel = (UndoImportViewModel)dialog.Content!;
        await TestWait.UntilAsync(() => viewModel.State == UndoDialogState.Confirm, () => $"not ready: {viewModel.State}");

        return (window, dialog, viewModel, shown);
    }

    private sealed class HeldResult(Func<Task> before, Func<Task> afterwards) : IPipelineBehavior<UndoPackageImportCommand, UndoPackageImportResult>
    {
        public async Task<UndoPackageImportResult> Handle(
            UndoPackageImportCommand request,
            RequestHandlerDelegate<UndoPackageImportResult> next,
            CancellationToken cancellationToken)
        {
            await before().ConfigureAwait(false);
            var result = await next().ConfigureAwait(false);
            await afterwards().ConfigureAwait(false);
            return result;
        }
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
