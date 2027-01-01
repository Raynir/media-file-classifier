using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Backups;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;

namespace MediaFileClassifier.Ui.Tests.Backups;

/// <summary>
/// The Restore window (E02-S09): the list, the check, the question, the restore and the undo.
/// </summary>
public sealed class RestoreLibraryViewModelTests
{
    private readonly RestoreBed restore = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task Next_OnAnotherLibrarysBackup_OffersANewLibrary() => TestApp.RunAsync(async () =>
    {
        restore.Check = _ => new LibraryBackupCheck(RestoreSourceState.Ok) { LibraryName = "Trips" };
        var window = await restore.OpenAsync();
        string? asked = null;
        window.RestoreAsNew = path =>
        {
            asked = path;
            return Task.CompletedTask;
        };

        await window.NextCommand.ExecuteAsync(null);

        Assert.True(window.HasOtherLibraryBackup);
        await window.RestoreAsNewLibraryCommand.ExecuteAsync(null);
        Assert.Equal(@"E:\Backups\a.mfcbackup", asked);
        Assert.True(restore.Closed);
    });

    [Fact]
    public async Task Initialize_ListsTheBackups_NewestChosen()
    {
        restore.List = new(true,
        [
            new RestorableBackup("a", RestorableBackupKind.Manual, BackupBed.Now, 2048) { ItemCount = 1 },
            new RestorableBackup("b", RestorableBackupKind.BeforeImport, BackupBed.Now.AddDays(-1), 10),
        ]);

        var window = await restore.OpenAsync();

        Assert.Equal("Choose a backup of Photos", window.ListHeading);
        Assert.Equal(window.Backups[0], window.Selected);
        Assert.Equal(("1 item", string.Empty), (window.Backups[0].Items, window.Backups[0].Kind));
        Assert.Equal("Before import", window.Backups[1].Kind);
        Assert.Contains("made before an import", window.Backups[1].AccessibleName, StringComparison.Ordinal);
        Assert.True(window.HasBackups);
        Assert.False(window.IsEmpty);
        Assert.False(window.IsFolderMissing);
        Assert.True(window.NextCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Initialize_WithNothing_IsEmpty_AndOnlyAChosenFolderIsReportedMissing(bool chosen)
    {
        var library = await restore.Bed.OpenAsync();
        if (chosen)
        {
            restore.Bed.Settings.Save(library.Library.Id, BackupBed.Folder, false);
        }

        restore.List = new(false, []);
        var window = restore.Create();

        await window.InitializeAsync(Token);

        Assert.True(window.IsEmpty);
        Assert.False(window.HasBackups);
        Assert.Equal(chosen, window.IsFolderMissing);
        Assert.False(window.NextCommand.CanExecute(null));
    }

    [Fact]
    public async Task EmptyList_BackUp_ClosesAndOpensTheBackUpWindow()
    {
        var window = await restore.OpenAsync();
        var opened = false;
        window.BackUp = () =>
        {
            opened = restore.Closed;
            return Task.CompletedTask;
        };

        await window.BackUpLibraryCommand.ExecuteAsync(null);

        Assert.True(opened);
    }

    [Fact]
    public async Task ChooseFile_PutsItFirstAndChoosesIt_Once()
    {
        var window = await restore.OpenAsync();
        await window.ChooseFileCommand.ExecuteAsync(null);
        Assert.Single(window.Backups);

        restore.Files.OpenPath = @"Z:\picked.mfcbackup";
        await window.ChooseFileCommand.ExecuteAsync(null);
        await window.ChooseFileCommand.ExecuteAsync(null);

        Assert.Equal(2, window.Backups.Count);
        Assert.Equal((@"Z:\picked.mfcbackup", "picked.mfcbackup"), (window.Selected!.Path, window.Selected.Title));
        Assert.Equal(window.Backups[0], window.Selected);
    }

    [Theory]
    [InlineData(RestoreSourceState.NotABackup, "This file isn't a library backup.")]
    [InlineData(RestoreSourceState.MetadataPackage, "This is a metadata package. Use Library › Import metadata….")]
    [InlineData(RestoreSourceState.Damaged, "The backup file is damaged.")]
    [InlineData(RestoreSourceState.NewerVersion, "This backup was made by a newer version of the app. Update the app to restore it.")]
    [InlineData(RestoreSourceState.NotReadable, "The backup can't be read now.")]
    public async Task Next_WithAnUnusableFile_SaysWhyOnTheList(RestoreSourceState state, string message)
    {
        restore.Check = _ => new LibraryBackupCheck(state);
        var window = await restore.OpenAsync();

        await window.NextCommand.ExecuteAsync(null);

        Assert.True(window.IsList);
        Assert.Equal(message, window.ListMessage);
        Assert.True(window.HasListMessage);
    }

    [Fact]
    public async Task Next_WithAnotherLibrarysBackup_OrTooLittleSpace_SaysSo()
    {
        restore.Check = _ => new LibraryBackupCheck(RestoreSourceState.Ok) { LibraryName = "Trips" };
        var window = await restore.OpenAsync();
        await window.NextCommand.ExecuteAsync(null);
        Assert.Equal("This is a backup of Trips, not Photos.", window.ListMessage);

        restore.Check = _ => new LibraryBackupCheck(RestoreSourceState.Ok) { IsOpenLibrary = true, MissingBytes = 1, RequiredBytes = 4096 };
        await window.NextCommand.ExecuteAsync(null);

        Assert.Equal($"Needs {Format.FileSize(4096)} free on D:.", window.ListMessage);
        Assert.True(window.IsList);
    }

    [Fact]
    public async Task Next_ThatThrows_SaysTheBackupCannotBeRead()
    {
        restore.Check = _ => throw new IOException("gone");
        var window = await restore.OpenAsync();

        await window.NextCommand.ExecuteAsync(null);

        Assert.True(window.IsList);
        Assert.Equal("The backup can't be read now.", window.ListMessage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Check_CancelledByButtonOrByClosing_ReturnsToTheList(bool closeWindow)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        restore.Check = _ =>
        {
            reached.SetResult();
            release.Wait(TestWait.DefaultTimeout);
            return new LibraryBackupCheck(RestoreSourceState.Ok) { IsOpenLibrary = true };
        };
        var window = await restore.OpenAsync();
        var check = window.NextCommand.ExecuteAsync(null);
        await reached.Task.WaitAsync(TestWait.Scale(TestWait.DefaultTimeout), Token);
        Assert.True(window.IsChecking);

        if (closeWindow)
        {
            window.WindowClosed();
        }
        else
        {
            window.CancelCheckCommand.Execute(null);
        }

        release.Set();
        await check;

        Assert.True(window.IsList);
        Assert.Empty(window.ListMessage);
    }

    [Fact]
    public async Task Next_Asks_WithTheBasicLines_AndBackReturns()
    {
        var window = await restore.OpenAsync();

        await window.NextCommand.ExecuteAsync(null);

        Assert.True(window.IsConfirm);
        Assert.Equal($"Restore Photos to {Format.DateTime(BackupBed.Now)}?", window.ConfirmTitle);
        Assert.Equal(3, window.ConfirmLines.Count);
        window.BackCommand.Execute(null);
        Assert.True(window.IsList);
    }

    [Fact]
    public async Task Confirm_AddsLinesForAnUpdateAndRunningWork_Once()
    {
        restore.Check = _ => new LibraryBackupCheck(RestoreSourceState.Ok) { IsOpenLibrary = true, NeedsUpdate = true, CreatedAt = BackupBed.Now.AddDays(-9) };
        restore.Leaving = new LeaveLibraryStatus("dir", "Photos", [LibraryWorkKind.Backup, LibraryWorkKind.MetadataExport, LibraryWorkKind.Backup], 2);
        var window = await restore.OpenAsync();

        await window.NextCommand.ExecuteAsync(null);

        Assert.EndsWith(Format.DateTime(BackupBed.Now.AddDays(-9)) + "?", window.ConfirmTitle, StringComparison.Ordinal);
        Assert.Equal(7, window.ConfirmLines.Count);
        Assert.Equal("Exporting metadata will be cancelled.", window.ConfirmLines[5]);
        Assert.Equal("The backup will be cancelled.", window.ConfirmLines[6]);
    }

    [Fact]
    public async Task Restore_RunsWithSteps_ThenClosesWithAToastThatUndoes()
    {
        var window = await ConfirmAsync();
        var undone = new List<string>();
        window.Undo = id =>
        {
            undone.Add(id);
            return Task.CompletedTask;
        };

        var run = await restore.RestoreAsync(window);

        var (request, result, _) = restore.Restores.Single();
        var command = Assert.IsType<RestoreLibraryFromBackupCommand>(request);
        Assert.Equal(@"E:\Backups\a.mfcbackup", command.BackupPath);
        Assert.True(window.IsRunning);
        Assert.False(restore.Activity.Finished.IsCompleted);
        Assert.Equal("Restoring Photos.", window.Announcement);
        Assert.Equal(4, window.Steps.Count);
        window.CloseCommand.Execute(null);
        Assert.False(restore.Closed);
        command.Progress!.Report(new RestoreLibraryProgress(RestoreLibraryStage.Replacing, 0.25));
        Assert.Equal((25d, false, false), (window.Percent, window.IsIndeterminate, window.CanCancelRestore));
        Assert.Equal(BackupStepState.Current, window.Steps[2].State);

        result.SetResult(new RestoreFromBackupResult((RestoreFromBackupFailure?)null) { Kept = new KeptLibraryData("kept-1", "db", BackupBed.Now, BackupBed.Now, 1) });
        await run;

        Assert.True(restore.Closed);
        Assert.True(restore.Activity.Finished.IsCompleted);
        var toast = Assert.Single(restore.Bed.Notifications.Sent);
        Assert.Equal(NotificationSeverity.Success, toast.Severity);
        Assert.Equal($"Photos was restored to {Format.DateTime(BackupBed.Now)}.", toast.Message);
        Assert.True(toast.IsKept);
        Assert.NotNull(toast.Library);
        await toast.Action!.Run!();
        Assert.Equal(["kept-1"], undone);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Restore_WithoutKeptDataOrAfterAnotherLibraryOpened_OffersNoUndo(bool otherIsOpen)
    {
        var window = await ConfirmAsync();
        window.Undo = _ => Task.CompletedTask;
        var run = await restore.RestoreAsync(window);

        restore.Restores.Single().Result.SetResult(new RestoreFromBackupResult((RestoreFromBackupFailure?)null)
        {
            OtherIsOpen = otherIsOpen,
            Kept = otherIsOpen ? new KeptLibraryData("kept-1", "db", BackupBed.Now, BackupBed.Now, 1) : null,
        });
        await run;

        Assert.Null(Assert.Single(restore.Bed.Notifications.Sent).Action);
    }

    [Fact]
    public async Task CancelWhileUnpacking_ReturnsToTheList()
    {
        var window = await ConfirmAsync();
        var run = await restore.RestoreAsync(window);
        Assert.True(window.CanCancelRestore);

        window.CancelRestoreCommand.Execute(null);
        await run;

        Assert.True(window.IsList);
        Assert.True(restore.Activity.Finished.IsCompleted);
        Assert.Empty(restore.Bed.Notifications.Sent);
    }

    [Fact]
    public async Task CancelAfterTheLibraryClosed_DoesNothing()
    {
        var window = await ConfirmAsync();
        var run = await restore.RestoreAsync(window);
        var (request, result, token) = restore.Restores.Single();
        ((RestoreLibraryFromBackupCommand)request).Progress!.Report(new RestoreLibraryProgress(RestoreLibraryStage.Closing, null));

        window.CancelRestoreCommand.Execute(null);

        Assert.False(token.IsCancellationRequested);
        result.SetResult(new RestoreFromBackupResult((RestoreFromBackupFailure?)null));
        await run;
    }

    [Fact]
    public async Task Restore_WhenStagedChangesAreKept_DoesNothing()
    {
        var window = await ConfirmAsync();
        restore.Unsaved.Ask = _ => Task.FromResult(UnsavedChangesChoice.Stay);
        using var editor = restore.Unsaved.Register(new DirtyEditor());

        await window.RestoreCommand.ExecuteAsync(null);

        Assert.True(window.IsConfirm);
        Assert.Empty(restore.Restores);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restore_TakenBackWhileTheQuestionIsUp_DoesNotRun(bool closes)
    {
        var window = await ConfirmAsync();
        var answer = new TaskCompletionSource<UnsavedChangesChoice>();
        restore.Unsaved.Ask = _ => answer.Task;
        using var editor = restore.Unsaved.Register(new DirtyEditor());

        var run = window.RestoreCommand.ExecuteAsync(null);
        if (closes)
        {
            window.WindowClosed();
        }
        else
        {
            window.BackCommand.Execute(null);
        }

        answer.SetResult(UnsavedChangesChoice.Discard);
        await run;

        Assert.Empty(restore.Restores);
    }

    [Fact]
    public async Task UndoOnTheToast_AfterAnotherLibraryOpened_DoesNothing()
    {
        var window = await ConfirmAsync();
        var undone = 0;
        window.Undo = _ =>
        {
            undone++;
            return Task.CompletedTask;
        };
        var run = await restore.RestoreAsync(window);
        restore.Restores.Single().Result.SetResult(new RestoreFromBackupResult((RestoreFromBackupFailure?)null) { Kept = new KeptLibraryData("kept-1", "db", BackupBed.Now, BackupBed.Now, 1) });
        await run;
        var action = Assert.Single(restore.Bed.Notifications.Sent).Action!;
        await restore.Bed.OpenAsync("Other");

        await action.Run!();

        Assert.Equal(0, undone);
    }

    [Fact]
    public async Task Restore_AfterAnotherLibraryOpened_OnlyCloses()
    {
        var window = await ConfirmAsync();
        await restore.Bed.OpenAsync("Other");

        await window.RestoreCommand.ExecuteAsync(null);

        Assert.True(restore.Closed);
        Assert.Empty(restore.Restores);
    }

    [Theory]
    [InlineData(RestoreFromBackupFailure.Busy, "Another library task is running")]
    [InlineData(RestoreFromBackupFailure.ImportRunning, "Wait until the metadata import is done")]
    [InlineData(RestoreFromBackupFailure.BackupMissing, "The backup file can't be found.")]
    [InlineData(RestoreFromBackupFailure.BackupDamaged, "The backup file is damaged.")]
    [InlineData(RestoreFromBackupFailure.NewerVersion, "This backup was made by a newer version of the app. Update the app to restore it.")]
    [InlineData(RestoreFromBackupFailure.NoSpace, "The drive D: is full. Free some space or choose another folder.")]
    [InlineData(RestoreFromBackupFailure.FileTooLarge, "The drive can't hold files of 4 GB or more (FAT32). Move the library to an NTFS drive, then restore again.")]
    [InlineData(RestoreFromBackupFailure.NotWritable, "The app can't write to the library folder.")]
    [InlineData(RestoreFromBackupFailure.NotReplaced, "The library's data couldn't be replaced.")]
    [InlineData(RestoreFromBackupFailure.OpenFailed, "The restored library couldn't be opened.")]
    [InlineData(RestoreFromBackupFailure.NoLibrary, "Something went wrong. The log has the details.")]
    public async Task Failure_SaysWhy_AndThatNothingChanged(RestoreFromBackupFailure failure, string reason)
    {
        var window = await FailAsync(new RestoreFromBackupResult(failure));

        Assert.True(window.IsFailed);
        Assert.Equal(reason + Environment.NewLine + "Your library is unchanged.", window.FailureText);
        Assert.True(window.CanChooseAnother);
        await window.CopyDetailsCommand.ExecuteAsync(null);
        Assert.Equal(window.FailureText, restore.Clipboard.Text);
    }

    [Fact]
    public async Task Failure_WithOtherLibraryOrMissingBytes_NamesThem()
    {
        var other = await FailAsync(new RestoreFromBackupResult(RestoreFromBackupFailure.OtherLibrary) { OtherLibraryName = "Trips" });
        Assert.StartsWith("This is a backup of Trips, not Photos.", other.FailureText, StringComparison.Ordinal);

        var space = await FailAsync(new RestoreFromBackupResult(RestoreFromBackupFailure.NoSpace) { MissingBytes = 1024 });
        Assert.StartsWith($"The drive D: is full. Free {Format.FileSize(1024)}", space.FailureText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NotPutBack_NamesTheKeptData_AndOffersToShowIt()
    {
        var window = await FailAsync(new RestoreFromBackupResult(RestoreFromBackupFailure.NotPutBack) { DataPath = @"D:\Libraries\Photos\kept" });

        Assert.Equal(@"The library couldn't be opened again. Its data is kept in D:\Libraries\Photos\kept.", window.FailureText);
        Assert.True(window.HasKeptData);
        Assert.False(window.CanChooseAnother);
        await window.ShowKeptDataCommand.ExecuteAsync(null);
        var shown = Assert.Single(restore.Bed.Platform.Revealed);
        Assert.Equal((@"D:\Libraries\Photos", "kept"), (shown.Folder.Id, shown.RelativePath));
    }

    [Fact]
    public async Task ARestoreThatThrows_Fails_AndChooseAnotherReturnsToTheList()
    {
        var window = await ConfirmAsync();
        var run = await restore.RestoreAsync(window);
        restore.Restores.Single().Result.SetException(new InvalidOperationException("boom"));
        await run;
        Assert.True(window.IsFailed);
        Assert.Equal(window.FailureText, window.Announcement);

        await window.ChooseAnotherCommand.ExecuteAsync(null);

        Assert.True(window.IsList);
        Assert.True(window.HasBackups);
    }

    [Fact]
    public async Task Undo_AsksThenRuns_WithoutUnpacking()
    {
        await restore.Bed.OpenAsync();
        var window = restore.Create();
        window.InitializeUndo("kept-1");
        Assert.True(window.IsConfirmUndo);
        Assert.Equal("Undo restore", window.ConfirmTitle);
        Assert.Single(window.ConfirmLines);

        var run = await restore.RestoreAsync(window);

        var (request, result, _) = restore.Restores.Single();
        Assert.Equal("kept-1", Assert.IsType<UndoLibraryRestoreCommand>(request).RestoreId);
        Assert.Equal(3, window.Steps.Count);
        Assert.False(window.CanCancelRestore);
        result.SetResult(new RestoreFromBackupResult((RestoreFromBackupFailure?)null));
        await run;
        var toast = Assert.Single(restore.Bed.Notifications.Sent);
        Assert.Equal("Photos is back to how it was before the restore.", toast.Message);
        Assert.True(toast.IsKept);
        Assert.Null(toast.Action);
        Assert.True(restore.Closed);
    }

    [Fact]
    public async Task UndoThatExpired_Fails_WithoutOfferingAnotherBackup()
    {
        await restore.Bed.OpenAsync();
        var window = restore.Create();
        window.InitializeUndo("old");
        var run = await restore.RestoreAsync(window);

        restore.Restores.Single().Result.SetResult(new RestoreFromBackupResult(RestoreFromBackupFailure.UndoExpired));
        await run;

        Assert.StartsWith("This restore can't be undone anymore.", window.FailureText, StringComparison.Ordinal);
        Assert.False(window.CanChooseAnother);
    }

    private async Task<RestoreLibraryViewModel> ConfirmAsync()
    {
        var window = await restore.OpenAsync();
        await window.NextCommand.ExecuteAsync(null);
        Assert.True(window.IsConfirm);
        return window;
    }

    private async Task<RestoreLibraryViewModel> FailAsync(RestoreFromBackupResult failed)
    {
        var window = await ConfirmAsync();
        var sent = restore.Restores.Count;
        var run = await restore.RestoreAsync(window);
        restore.Restores.ElementAt(sent).Result.SetResult(failed);
        await run;
        return window;
    }

    private sealed class DirtyEditor : IStagedEditor
    {
        public bool HasUnsavedChanges => true;

        public string Description => "one item";

        public Task<bool> SaveAsync() => Task.FromResult(true);

        public void Discard()
        {
        }
    }
}
