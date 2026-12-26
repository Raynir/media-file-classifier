using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Tests.Export;
using MediaFileClassifier.Ui.ViewModels.Backups;
using MediaFileClassifier.Ui.Views.Backups;
using MediaFileClassifier.UseCases.Libraries.BackUpLibrary;
using MediaFileClassifier.UseCases.Libraries.DeleteLibrary;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;

namespace MediaFileClassifier.Ui.Tests.Backups;

/// <summary>
/// Each state of the Back up and Restore windows shows its panel and focuses its intended button.
/// </summary>
public sealed class BackupViewTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task BackUp_EachState_ShowsItsPanel_AndFocusesItsButton(bool succeeds) => TestApp.RunAsync(async () =>
    {
        var bed = new BackupBed();
        await bed.OpenAsync();
        bed.Sender.Answer = request => request is GetLibraryDeletionInfoQuery
            ? new LibraryDeletionInfo("dir", "Photos", 2, true, null)
            : new LibraryBackupEstimate(10, 0, 0);
        var model = new BackUpLibraryViewModel(
            bed.Sender, bed.Session, bed.Runner, bed.Settings, bed.Platform, new FakeDriveSpace { Free = 1000 }, bed.Localizer);
        await model.InitializeAsync(Token);
        var view = new BackUpLibraryView { DataContext = model };
        var window = Show(view);

        AssertState(window, "OptionsPanel", "BackUpButton");
        model.BackUpCommand.Execute(null);
        AssertState(window, "RunningPanel", "RunInBackgroundButton");
        if (succeeds)
        {
            bed.Sender.Last.Succeed();
            AssertState(window, "DonePanel", "ShowInFolderButton");
        }
        else
        {
            bed.Sender.Last.Fail(BackUpLibraryFailure.Other);
            AssertState(window, "FailedPanel", "TryAgainButton");
        }

        window.Close();
    });

    [Fact]
    public Task Restore_FromTheListToAFailure_FocusesEachStatesControl() => TestApp.RunAsync(async () =>
    {
        var restore = new RestoreBed();
        using var release = new ManualResetEventSlim();
        restore.Check = _ =>
        {
            release.Wait(TestWait.DefaultTimeout);
            return new LibraryBackupCheck(RestoreSourceState.Ok) { IsOpenLibrary = true };
        };
        var model = await restore.OpenAsync();
        var view = new RestoreLibraryView { DataContext = model };
        var window = Show(view);

        Assert.True(Panel(window, "ListPanel").IsVisible);
        Assert.IsType<ListBoxItem>(window.FocusManager!.GetFocusedElement());

        var check = model.NextCommand.ExecuteAsync(null);
        AssertState(window, "CheckingPanel", "CancelCheckButton");
        release.Set();
        await check;
        AssertState(window, "ConfirmPanel", "ConfirmCancelButton");
        var run = await restore.RestoreAsync(model);
        Dispatcher.UIThread.RunJobs();
        Assert.True(Panel(window, "RunningPanel").IsVisible);
        restore.Restores.Single().Result.SetResult(new RestoreFromBackupResult(RestoreFromBackupFailure.Other));
        await run;
        AssertState(window, "FailedPanel", "FailedCloseButton");
        window.Close();
    });

    [Fact]
    public Task Restore_WithNoBackups_FocusesChooseFile() => TestApp.RunAsync(async () =>
    {
        var restore = new RestoreBed { List = new(true, []) };
        var model = await restore.OpenAsync();

        var window = Show(new RestoreLibraryView { DataContext = model });

        AssertState(window, "EmptyPanel", "ChooseFileButton");
        window.Close();
    });

    [Fact]
    public Task Restore_Undo_FocusesCancel() => TestApp.RunAsync(async () =>
    {
        var restore = new RestoreBed();
        await restore.Bed.OpenAsync();
        var model = restore.Create();
        model.InitializeUndo("kept-1");

        var window = Show(new RestoreLibraryView { DataContext = model });

        AssertState(window, "UndoPanel", "UndoCancelButton");
        window.Close();
    });

    private static Window Show(Control content)
    {
        var window = new Window { Content = content, Width = 600, Height = 500 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static Control Panel(Window window, string name) =>
        window.GetVisualDescendants().OfType<Control>().First(control => control.Name == name);

    private static void AssertState(Window window, string panel, string focused)
    {
        Dispatcher.UIThread.RunJobs();
        Assert.True(Panel(window, panel).IsVisible, panel + " is hidden");
        Assert.Equal(focused, (window.FocusManager!.GetFocusedElement() as Control)?.Name);
    }
}
