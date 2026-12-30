using System.Globalization;
using Avalonia.Controls;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Libraries;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Tests.Backups;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Tests.Shell;

/// <summary>
/// Tests for <see cref="QuitGuard"/> without a system tray (D027, E05-S01-T07).
/// </summary>
public sealed class QuitGuardTests
{
    private readonly FakeJobSystem jobs = new();
    private readonly InMemorySettingsStore settings = new();

    [Fact]
    public async Task ConfirmAndStopAsync_PendingWork_AsksAndStopsOnQuit()
    {
        jobs.Pending = 340;
        CloseQuestionViewModel? shown = null;

        var quit = await Guard().ConfirmAndStopAsync(confirmation =>
        {
            shown = confirmation;
            return Task.FromResult(CloseAnswer.Quit);
        });

        Assert.True(quit);
        Assert.True(jobs.Stopped);
        Assert.Equal("340 items are still processing.", shown!.Message);
        Assert.Equal(CloseWindowBehavior.Ask, settings.Get(KnownSettings.CloseWindow));
    }

    [Fact]
    public async Task ConfirmAndStopAsync_AfterQuitWithoutAsking_StopsWithoutAsking()
    {
        jobs.Pending = 12;
        var guard = Guard();
        guard.QuitWithoutAsking();
        var asked = false;

        var quit = await guard.ConfirmAndStopAsync(_ =>
        {
            asked = true;
            return Task.FromResult(CloseAnswer.Cancel);
        });

        Assert.True(quit);
        Assert.False(asked);
        Assert.True(jobs.Stopped);
    }

    [Fact]
    public async Task QuitWithoutAskingAsync_WhenTheShutdownIsCancelled_AsksAgainNextTime()
    {
        jobs.Pending = 12;
        var guard = Guard();

        var quitting = await guard.QuitWithoutAskingAsync(() => false);
        var asked = false;
        await guard.ConfirmAndStopAsync(_ =>
        {
            asked = true;
            return Task.FromResult(CloseAnswer.Cancel);
        });

        Assert.False(quitting);
        Assert.True(asked);
    }

    [Fact]
    public async Task QuitWithoutAskingAsync_WhenTheAppCloses_ReportsIt_AndDoesNotAsk()
    {
        jobs.Pending = 12;
        var guard = Guard();

        var quitting = await guard.QuitWithoutAskingAsync(() => true);
        var quit = await guard.ConfirmAndStopAsync(_ => throw new InvalidOperationException("Shouldn't ask."));

        Assert.True(quitting);
        Assert.True(quit);
    }

    [Fact]
    public async Task ConfirmAndStopAsync_Cancelled_KeepsRunning()
    {
        jobs.Pending = 1;

        var quit = await Guard().ConfirmAndStopAsync(_ => Task.FromResult(CloseAnswer.Cancel));

        Assert.False(quit);
        Assert.False(jobs.Stopped);
    }

    [Fact]
    public async Task ConfirmAndStopAsync_RememberedQuit_IsSaved_AndThenNotAsked()
    {
        jobs.Pending = 5;
        await Guard().ConfirmAndStopAsync(confirmation =>
        {
            confirmation.RememberChoice = true;
            return Task.FromResult(CloseAnswer.Quit);
        });
        var asked = false;

        var quit = await Guard().ConfirmAndStopAsync(_ =>
        {
            asked = true;
            return Task.FromResult(CloseAnswer.Cancel);
        });

        Assert.Equal(CloseWindowBehavior.Quit, settings.Get(KnownSettings.CloseWindow));
        Assert.False(asked);
        Assert.True(quit);
    }

    [Fact]
    public async Task ConfirmAndStopAsync_NothingPending_QuitsWithoutAsking()
    {
        var quit = await Guard().ConfirmAndStopAsync(_ => throw new InvalidOperationException("Shouldn't ask."));

        Assert.True(quit);
        Assert.True(jobs.Stopped);
    }

    [Fact]
    public Task ConfirmAndStopAsync_DuringABackup_AsksAndStaysOrCancelsIt() => TestApp.RunAsync(async () =>
    {
        var bed = new BackupBed();
        var run = bed.Runner.StartAsync("Photos", BackupBed.Folder, false);
        var guard = Guard(bed.Runner);
        settings.SetValue(KnownSettings.CloseWindow, CloseWindowBehavior.Quit);

        var stayed = await guard.ConfirmAndStopAsync(Never, askAboutBackup: () => Task.FromResult(false));
        Assert.False(stayed);
        Assert.False(jobs.Stopped);
        Assert.Equal(BackupRunState.Running, bed.Runner.State);

        var quit = await guard.ConfirmAndStopAsync(Never, askAboutBackup: () => Task.FromResult(true));

        Assert.True(quit);
        Assert.True(run.IsCompleted);
        Assert.Equal(BackupRunState.Idle, bed.Runner.State);
        Assert.True(jobs.Stopped);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ConfirmAndStopAsync_ShuttingDownOrAlreadyConfirmed_CancelsTheBackupWithoutAsking(bool shuttingDown) =>
        TestApp.RunAsync(async () =>
        {
            var bed = new BackupBed();
            _ = bed.Runner.StartAsync("Photos", BackupBed.Folder, false);
            var guard = Guard(bed.Runner);
            if (!shuttingDown)
            {
                guard.QuitWithoutAsking();
            }

            var quit = await guard.ConfirmAndStopAsync(
                Never,
                reason: shuttingDown ? CloseReason.SystemShutdown : CloseReason.Window,
                askAboutBackup: () => throw new InvalidOperationException("Shouldn't ask."));

            Assert.True(quit);
            Assert.Equal(BackupRunState.Idle, bed.Runner.State);
        });

    [Fact]
    public Task ConfirmAndStopAsync_WithoutABackup_LetsNoAutomaticOneStartAnyMore() => TestApp.RunAsync(async () =>
    {
        var bed = new BackupBed();
        await bed.OpenAsync();

        Assert.True(await Guard(bed.Runner).ConfirmAndStopAsync(Never, askAboutBackup: () => throw new InvalidOperationException("Shouldn't ask.")));
        await bed.Runner.StartAutomaticAsync();

        Assert.Empty(bed.Sender.Backups);
    });

    [Fact]
    public Task ConfirmAndStopAsync_DuringAnAutomaticBackup_AsksToo() => TestApp.RunAsync(async () =>
    {
        var bed = new BackupBed();
        await bed.OpenAsync();
        _ = bed.Runner.StartAutomaticAsync();
        settings.SetValue(KnownSettings.CloseWindow, CloseWindowBehavior.Quit);
        var asked = 0;

        await Guard(bed.Runner).ConfirmAndStopAsync(Never, askAboutBackup: () =>
        {
            asked++;
            return Task.FromResult(true);
        });

        Assert.Equal(1, asked);
        Assert.Equal(BackupRunState.Idle, bed.Runner.State);
        Assert.Empty(bed.Notifications.Sent);
    });

    [Fact]
    public Task Close_DuringARestore_HoldsTheWindowUntilItEnds() => TestApp.RunAsync(async () =>
    {
        var restores = new RestoreActivity();
        var blocker = new RecordingBlocker();
        var window = new Window();
        var closed = false;
        window.Closed += (_, _) => closed = true;
        settings.SetValue(KnownSettings.CloseWindow, CloseWindowBehavior.Quit);
        Guard(restores: restores, blocker: blocker).Attach(window);
        window.Show();
        var running = restores.Begin();

        window.Close();
        window.Close();

        Assert.False(closed);
        Assert.False(jobs.Stopped);
        Assert.Equal(["Restoring a backup"], blocker.Reasons);
        running.Dispose();
        await TestWait.UntilAsync(() => closed, () => "the window didn't close");
        Assert.True(jobs.Stopped);
        Assert.Equal(1, blocker.Released);
    });

    [Fact]
    public Task Close_DuringARestore_WhenStoppingFails_StillWaitsForIt() => TestApp.RunAsync(async () =>
    {
        var restores = new RestoreActivity();
        var window = new Window();
        var closed = false;
        window.Closed += (_, _) => closed = true;
        Guard(restores: restores).Attach(window);
        window.Show();
        jobs.CountFails = true;
        var running = restores.Begin();

        window.Close();

        Assert.False(closed);
        running.Dispose();
        await TestWait.UntilAsync(() => closed, () => "the window didn't close");
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RestoreWindow_WhileRunning_StaysOpen_AndLetsTheMainWindowBeAsked(bool overADialog) => TestApp.RunAsync(() =>
    {
        var main = new Window();
        main.Show();
        var owner = main;
        if (overADialog)
        {
            owner = new Window();
            _ = owner.ShowDialog(main);
        }

        var dialog = new Window();
        var running = true;
        using var held = BackupDialogs.HoldWhileRunning(dialog, owner, main, () => running);
        _ = dialog.ShowDialog(owner);
        var asked = 0;
        main.Closing += (_, e) =>
        {
            asked++;
            e.Cancel = true;
        };

        dialog.Close();
        if (overADialog)
        {
            owner.Close();
        }

        main.Close();

        Assert.Equal(1, asked);
        Assert.True(dialog.IsVisible);
        Assert.True(owner.IsVisible);
        running = false;
        dialog.Close();
        Assert.False(dialog.IsVisible);
    });

    [Fact]
    public async Task ConfirmAndStopAsync_WhileAnImportsMatchesMerge_StopsThemAndWaitsBeforeTheJobsStop()
    {
        var work = new LibraryWorkRegistry();
        var library = HeldLibrary.Intercept<IOpenLibrary>.Wrap(null!, (_, args) => args);
        using var merge = work.Begin(library, LibraryWorkKind.ImportMerge, TestContext.Current.CancellationToken);

        var quitting = Guard(work: work).ConfirmAndStopAsync(_ => throw new InvalidOperationException("Shouldn't ask."));

        Assert.True(merge.Token.IsCancellationRequested || await CancelledAsync(merge.Token));
        Assert.False(quitting.IsCompleted);
        Assert.False(jobs.Stopped);
        merge.Dispose();
        Assert.True(await quitting.WaitAsync(TestWait.DefaultTimeout, TestContext.Current.CancellationToken));
        Assert.True(jobs.Stopped);
    }

    private static async Task<bool> CancelledAsync(CancellationToken token)
    {
        await TestWait.UntilAsync(() => token.IsCancellationRequested, () => "the merge to be told to stop");
        return true;
    }

    private static Task<CloseAnswer> Never(CloseQuestionViewModel confirmation) => throw new InvalidOperationException("Shouldn't ask.");

    private QuitGuard Guard(LibraryBackupRunner? backups = null, RestoreActivity? restores = null, IShutdownBlocker? blocker = null, LibraryWorkRegistry? work = null)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        return new QuitGuard(
            jobs,
            settings,
            TestLocalizer.EnUs(),
            NullLogger<QuitGuard>.Instance,
            work: work,
            shutdownBlocker: blocker,
            backups: backups,
            restores: restores);
    }

    private sealed class RecordingBlocker : IShutdownBlocker
    {
        public List<string> Reasons { get; } = [];

        public int Released { get; private set; }

        public IDisposable Block(nint window, string reason)
        {
            Reasons.Add(reason);
            return new Hold(this);
        }

        private sealed class Hold(RecordingBlocker owner) : IDisposable
        {
            public void Dispose() => owner.Released++;
        }
    }

    private sealed class FakeJobSystem : IJobSystem
    {
        public int Pending { get; set; }

        public bool Stopped { get; private set; }

        public IJobScheduler? Current => null;

        public Task<IJobScheduler> StartAsync(IOpenLibrary library, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task StopAsync()
        {
            Stopped = true;
            return Task.CompletedTask;
        }

        public bool CountFails { get; set; }

        public Task<int> CountPendingAsync(CancellationToken cancellationToken = default) =>
            CountFails ? Task.FromException<int>(new InvalidOperationException("Closed.")) : Task.FromResult(Pending);
    }
}
