using Avalonia.Controls;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Tests.Backups;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.UseCases.Analysis.AutoAnalyze;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Shell;

/// <summary>
/// Closing the main window with a system tray (E05-S07): which way each reason goes, the question, and what comes before hiding.
/// </summary>
public sealed class QuitGuardTrayTests
{
    [Fact]
    public Task Close_WhileWorkRemains_HidesAndKeepsWorking() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed(CloseWindowBehavior.KeepRunningWhileWorkRemains, pending: 3);

        bed.Window.Close();

        await HiddenAsync(bed);
        Assert.False(bed.Jobs.Stopped);
        Assert.NotNull(bed.Icon.Shown);
    });

    [Fact]
    public Task Close_WithNothingToDo_Quits_ExceptWithAlways() => TestApp.RunAsync(async () =>
    {
        using var whileWork = Bed(CloseWindowBehavior.KeepRunningWhileWorkRemains);
        whileWork.Window.Close();
        await ClosedAsync(whileWork);

        using var always = Bed(CloseWindowBehavior.AlwaysKeepRunning);
        always.Window.Close();
        await HiddenAsync(always);
    });

    [Theory]
    [InlineData(WindowCloseReason.ApplicationShutdown)]
    [InlineData(WindowCloseReason.OSShutdown)]
    public Task ExitAndShutdown_QuitWhateverTheSettingIs(WindowCloseReason reason) => TestApp.RunAsync(async () =>
    {
        using var bed = Bed(CloseWindowBehavior.AlwaysKeepRunning, pending: 3);

        bed.Close(reason);

        await ClosedAsync(bed);
        Assert.True(bed.Jobs.Stopped);
        Assert.Null(bed.Icon.Shown);
    });

    [Fact]
    public Task ConfirmedQuit_QuitsWithoutAsking() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed(CloseWindowBehavior.Ask, pending: 3);

        var quitting = await bed.Guard.QuitWithoutAskingAsync(() =>
        {
            bed.Close(WindowCloseReason.ApplicationShutdown);
            return false;
        });

        Assert.True(quitting);
        Assert.True(bed.IsClosed);
    });

    [Fact]
    public Task HiddenApp_WhenWindowsShutsDown_Quits() => TestApp.RunAsync(async () =>
    {
        using var bed = await HiddenBedAsync();

        bed.Close(WindowCloseReason.OSShutdown);

        await ClosedAsync(bed);
        Assert.True(bed.Jobs.Stopped);
        Assert.Null(bed.Icon.Shown);
    });

    [Fact]
    public Task HiddenApp_WhenWindowsShutsDownDuringARestore_HoldsItWithAVisibleWindow() => TestApp.RunAsync(async () =>
    {
        var blocker = new RecordingBlocker();
        using var bed = Bed(CloseWindowBehavior.AlwaysKeepRunning, blocker: blocker);
        bed.Window.Close();
        await HiddenAsync(bed);
        var restore = bed.Restores.Begin();

        bed.Close(WindowCloseReason.OSShutdown);

        Assert.True(bed.Window.IsVisible);
        Assert.Equal(["Restoring a backup"], blocker.Reasons);
        Assert.False(bed.IsClosed);
        restore.Dispose();
        await ClosedAsync(bed);
    });

    [Fact]
    public Task HiddenApp_WhenWindowsShutsDown_ShowsItsWindowWhileItStops() => TestApp.RunAsync(async () =>
    {
        // Windows ends an app that refuses the shutdown without a visible window.
        using var bed = await HiddenBedAsync();
        var shown = false;
        bed.Window.PropertyChanged += (_, e) => shown |= e.Property == Avalonia.Visual.IsVisibleProperty && bed.Window.IsVisible;

        bed.Close(WindowCloseReason.OSShutdown);

        Assert.True(shown);
        await ClosedAsync(bed);
    });

    [Fact]
    public Task WindowsShutdown_WhileTheQuestionIsOpen_Quits() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed(CloseWindowBehavior.Ask, pending: 3);
        bed.Window.Close();
        await QuestionAsync(bed);

        bed.Close(WindowCloseReason.OSShutdown);

        await ClosedAsync(bed);
        Assert.True(bed.Jobs.Stopped);
    });

    [Fact]
    public Task Question_KeepRunning_Hides_AndRemembers() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed(CloseWindowBehavior.Ask, pending: 3);
        bed.Window.Close();
        var question = await QuestionAsync(bed);

        question.RememberChoice = true;
        question.KeepRunningCommand.Execute(null);

        await HiddenAsync(bed);
        Assert.Equal(CloseWindowBehavior.KeepRunningWhileWorkRemains, bed.Settings.Get(KnownSettings.CloseWindow));
    });

    [Fact]
    public Task Question_KeepRunning_WhenTheSettingCannotBeSaved_StillHides() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed(CloseWindowBehavior.Ask, pending: 3);
        bed.Settings.WriteFailure = new IOException("The disk is full.");
        bed.Window.Close();
        var question = await QuestionAsync(bed);

        question.RememberChoice = true;
        question.Answer(CloseAnswer.KeepRunning);

        await HiddenAsync(bed);
        Assert.False(bed.IsClosed);
        Assert.False(bed.Jobs.Stopped);
    });

    [Fact]
    public Task Question_WhenTheHiddenWindowIsClosedFromOutside_ComesWithTheWindow() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed(CloseWindowBehavior.Ask, pending: 3);
        bed.Window.Close();
        (await QuestionAsync(bed)).Answer(CloseAnswer.KeepRunning);
        await HiddenAsync(bed);

        bed.Window.Close();

        var question = await QuestionAsync(bed);
        Assert.True(bed.Window.IsVisible);
        question.Answer(CloseAnswer.Cancel);
        await TestWait.UntilAsync(() => bed.Window.OwnedWindows.Count == 0, () => "the question didn't close");
        Assert.False(bed.IsClosed);
    });

    [Fact]
    public Task ItemsHeldForAMomentBeforeTheirJob_CountAsWork() => TestApp.RunAsync(async () =>
    {
        await using var app = TestServices.Build(fullStack: true);
        await app.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand("Family", app.Root), TestContext.Current.CancellationToken);
        app.Services.GetRequiredService<ISettingsStore>().SetValue(KnownSettings.AnalyzeAutomatically, true);
        var window = new Window();
        app.Services.GetRequiredService<QuitGuard>().Attach(window);
        window.Show();
        app.Services.GetRequiredService<AutoAnalyzeBatcher>().Add(app.Services.GetRequiredService<IJobSystem>().Current!, Id<MediaItem>.New());

        window.Close();

        await TestWait.UntilAsync(() => window.OwnedWindows.Count == 1, () => "no question");
        var question = Assert.IsType<CloseQuestionViewModel>(window.OwnedWindows[0].Content);
        Assert.Equal("1 item is still processing.", question.Message);
        question.Answer(CloseAnswer.Quit);
        await TestWait.UntilAsync(() => !window.IsVisible, () => "the window didn't close");
    });

    [Fact]
    public Task Question_Quit_AsksAgainAboutABackupThatBeganMeanwhile() => TestApp.RunAsync(async () =>
    {
        var backup = new BackupBed();
        using var bed = Bed(CloseWindowBehavior.Ask, pending: 3, backups: backup.Runner);
        bed.Window.Close();
        var question = await QuestionAsync(bed);
        _ = backup.Runner.StartAsync("Photos", BackupBed.Folder, false);

        question.Answer(CloseAnswer.Quit);

        await TestWait.UntilAsync(
            () => bed.Window.OwnedWindows is [{ Content: not CloseQuestionViewModel }], () => "no question about the backup");
        Assert.Equal(BackupRunState.Running, backup.Runner.State);
        bed.Window.OwnedWindows[0].Close(true);
        await TestWait.UntilAsync(() => bed.Window.OwnedWindows.Count == 0, () => "the question didn't close");
        Assert.False(bed.IsClosed);
        Assert.Equal(BackupRunState.Running, backup.Runner.State);
    });

    [Fact]
    public Task Question_Cancel_Stays_AndRemembersNothing() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed(CloseWindowBehavior.Ask, pending: 3);
        bed.Window.Close();
        var question = await QuestionAsync(bed);

        question.RememberChoice = true;
        question.CancelCommand.Execute(null);

        await TestWait.UntilAsync(() => bed.Window.OwnedWindows.Count == 0, () => "the question didn't close");
        Assert.True(bed.Window.IsVisible);
        Assert.Equal(CloseWindowBehavior.Ask, bed.Settings.Get(KnownSettings.CloseWindow));

        // The next closing asks again, once the first has ended.
        await TestWait.UntilAsync(
            () =>
            {
                bed.Window.Close();
                return Question(bed) is not null;
            },
            () => "no second question");
    });

    [Fact]
    public Task Exit_WithAsk_OffersToKeepRunningToo() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed(CloseWindowBehavior.Ask, pending: 3);
        bed.Close(WindowCloseReason.ApplicationShutdown);

        var question = await QuestionAsync(bed);
        Assert.True(question.CanKeepRunning);
        question.KeepRunningCommand.Execute(null);

        await HiddenAsync(bed);
    });

    [Fact]
    public Task IconThatCannotBeCreated_AsksWithoutKeepRunning_AndKeepsTheSetting() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed(CloseWindowBehavior.Ask, pending: 3);
        bed.Icon.ShowFails = true;
        bed.Window.Close();
        var first = await QuestionAsync(bed);
        first.RememberChoice = true;
        first.KeepRunningCommand.Execute(null);

        await TestWait.UntilAsync(() => Question(bed) is { } next && next != first, () => "no second question");

        Assert.True(bed.Window.IsVisible);
        Assert.False(Question(bed)!.CanKeepRunning);
        Assert.Equal(CloseWindowBehavior.Ask, bed.Settings.Get(KnownSettings.CloseWindow));
    });

    [Fact]
    public Task StagedEdits_AreAskedAboutBeforeHiding() => TestApp.RunAsync(async () =>
    {
        var editor = new StagedEdit();
        var choice = UnsavedChangesChoice.Stay;
        var unsaved = new UnsavedChangesGuard(TestLocalizer.EnUs()) { Ask = _ => Task.FromResult(choice) };
        using var registered = unsaved.Register(editor);
        using var bed = Bed(CloseWindowBehavior.AlwaysKeepRunning, unsaved: unsaved);

        bed.Window.Close();
        Assert.True(bed.Window.IsVisible);
        Assert.True(editor.HasUnsavedChanges);

        choice = UnsavedChangesChoice.Discard;
        bed.Window.Close();

        await HiddenAsync(bed);
        Assert.False(editor.HasUnsavedChanges);
    });

    [Fact]
    public Task StagedEdits_KeepTheReason_SoExitStillQuits() => TestApp.RunAsync(async () =>
    {
        var editor = new StagedEdit();
        var unsaved = new UnsavedChangesGuard(TestLocalizer.EnUs()) { Ask = _ => Task.FromResult(UnsavedChangesChoice.Discard) };
        using var registered = unsaved.Register(editor);
        using var bed = Bed(CloseWindowBehavior.AlwaysKeepRunning, pending: 3, unsaved: unsaved);

        bed.Close(WindowCloseReason.ApplicationShutdown);

        await ClosedAsync(bed);
    });

    [Fact]
    public Task TrayQuit_WithPendingItems_QuitsWithoutAsking() => TestApp.RunAsync(async () =>
    {
        using var bed = await HiddenBedAsync();

        bed.Icon.Quit();

        await ClosedAsync(bed);
        Assert.True(bed.Tray.IsQuitting);
    });

    [Fact]
    public Task TrayQuit_DuringABackup_BringsTheWindowBackWithTheQuestion() => TestApp.RunAsync(async () =>
    {
        var backup = new BackupBed();
        _ = backup.Runner.StartAsync("Photos", BackupBed.Folder, false);
        using var bed = Bed(CloseWindowBehavior.KeepRunningWhileWorkRemains, backups: backup.Runner);
        bed.Window.Close();
        await HiddenAsync(bed);

        bed.Icon.Quit();

        await TestWait.UntilAsync(() => bed.Window.OwnedWindows.Count == 1, () => "no question about the backup");
        Assert.True(bed.Window.IsVisible);
        Assert.Null(bed.Icon.Shown);
        Assert.Equal(BackupRunState.Running, backup.Runner.State);

        bed.Window.OwnedWindows[0].Close(false);
        await ClosedAsync(bed);
        Assert.Equal(BackupRunState.Idle, backup.Runner.State);
    });

    [Fact]
    public Task TrayQuit_DuringAnUndo_WaitsForIt() => TestApp.RunAsync(async () =>
    {
        using var bed = await HiddenBedAsync();
        var undo = bed.Work.TryBeginReopeningUndo();
        Assert.NotNull(undo);

        bed.Icon.Quit();

        await TestWait.UntilAsync(() => bed.Work.IsQuitting, () => "quitting didn't begin");
        Assert.False(bed.IsClosed);
        undo.Dispose();
        await ClosedAsync(bed);
    });

    [Theory]
    [InlineData("backup")]
    [InlineData("restore")]
    [InlineData("undo")]
    public Task RunningWork_CountsAsWork(string kind) => TestApp.RunAsync(async () =>
    {
        var backup = new BackupBed();
        using var bed = Bed(CloseWindowBehavior.KeepRunningWhileWorkRemains, backups: backup.Runner);
        using var running = kind switch
        {
            "restore" => bed.Restores.Begin(),
            "undo" => bed.Work.TryBeginReopeningUndo(),
            _ => null,
        };
        if (kind == "backup")
        {
            _ = backup.Runner.StartAsync("Photos", BackupBed.Folder, false);
        }

        bed.Window.Close();

        await HiddenAsync(bed);
        Assert.False(bed.Jobs.Stopped);
    });

    private static TrayBed Bed(
        CloseWindowBehavior setting,
        int pending = 0,
        LibraryBackupRunner? backups = null,
        UnsavedChangesGuard? unsaved = null,
        IShutdownBlocker? blocker = null)
    {
        var bed = new TrayBed(backups, unsaved, blocker);
        bed.Set(setting);
        bed.Jobs.Pending = pending;
        return bed;
    }

    private static async Task<TrayBed> HiddenBedAsync()
    {
        var bed = Bed(CloseWindowBehavior.KeepRunningWhileWorkRemains, pending: 3);
        bed.Window.Close();
        await HiddenAsync(bed);
        return bed;
    }

    private static Task HiddenAsync(TrayBed bed) =>
        TestWait.UntilAsync(() => bed.Tray.HiddenSince is not null && !bed.Window.IsVisible, () => "the window didn't hide");

    private static Task ClosedAsync(TrayBed bed) => TestWait.UntilAsync(() => bed.IsClosed, () => "the window didn't close");

    private static CloseQuestionViewModel? Question(TrayBed bed) =>
        bed.Window.OwnedWindows.Select(window => window.Content).OfType<CloseQuestionViewModel>().FirstOrDefault();

    private static async Task<CloseQuestionViewModel> QuestionAsync(TrayBed bed)
    {
        await TestWait.UntilAsync(() => Question(bed) is not null, () => "no question");
        return Question(bed)!;
    }

    private sealed class RecordingBlocker : IShutdownBlocker
    {
        public List<string> Reasons { get; } = [];

        public IDisposable Block(nint window, string reason)
        {
            Reasons.Add(reason);
            return new MemoryStream();
        }
    }

    private sealed class StagedEdit : IStagedEditor
    {
        public bool HasUnsavedChanges { get; private set; } = true;

        public string Description => "one item";

        public Task<bool> SaveAsync()
        {
            HasUnsavedChanges = false;
            return Task.FromResult(true);
        }

        public void Discard() => HasUnsavedChanges = false;
    }
}
