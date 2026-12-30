using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Shell;
using static MediaFileClassifier.Infrastructure.Abstractions.Settings.CloseWindowBehavior;

namespace MediaFileClassifier.Ui.Tests.Shell;

/// <summary>
/// The decision table of the system tray design (E05-S07, D1339, D1342): every reason, setting and state.
/// </summary>
public sealed class CloseDecisionTests
{
    private static readonly CloseWindowBehavior[] EverySetting = Enum.GetValues<CloseWindowBehavior>();

    private static readonly CloseState Idle = new();
    private static readonly CloseState NoLibrary = new(IsLibraryOpen: false);
    private static readonly CloseState Items = new(PendingItems: 3);
    private static readonly CloseState Backup = new(IsBackupRunning: true);
    private static readonly CloseState Restore = new(IsRestoreRunning: true, IsLibraryOpen: false);
    private static readonly CloseState Undo = new(IsUndoRunning: true);

    /// <summary>
    /// Gets the table for the window's own closing: setting, state, action.
    /// </summary>
    public static TheoryData<CloseWindowBehavior, CloseState, CloseAction> WindowRows
    {
        get
        {
            var rows = new TheoryData<CloseWindowBehavior, CloseState, CloseAction>();
            void Add(CloseWindowBehavior setting, CloseAction idle, CloseAction noLibrary, CloseAction items, CloseAction backup, CloseAction restore, CloseAction undo)
            {
                rows.Add(setting, Idle, idle);
                rows.Add(setting, NoLibrary, noLibrary);
                rows.Add(setting, Items, items);
                rows.Add(setting, Items with { IsPaused = true }, items);
                rows.Add(setting, Backup, backup);
                rows.Add(setting, Backup with { PendingItems = 3 }, backup);
                rows.Add(setting, Restore, restore);
                rows.Add(setting, Undo, undo);
            }

            Add(Ask, CloseAction.Quit, CloseAction.Quit, CloseAction.Ask, CloseAction.Ask, CloseAction.Ask, CloseAction.Ask);
            Add(Quit, CloseAction.Quit, CloseAction.Quit, CloseAction.Quit, CloseAction.AskAboutBackup, CloseAction.Quit, CloseAction.Quit);
            Add(KeepRunningWhileWorkRemains, CloseAction.Quit, CloseAction.Quit, CloseAction.Hide, CloseAction.Hide, CloseAction.Hide, CloseAction.Hide);
            Add(AlwaysKeepRunning, CloseAction.Hide, CloseAction.Quit, CloseAction.Hide, CloseAction.Hide, CloseAction.Hide, CloseAction.Hide);
            return rows;
        }
    }

    [Theory]
    [MemberData(nameof(WindowRows))]
    public void Window_FollowsTheSetting(CloseWindowBehavior setting, CloseState state, CloseAction expected) =>
        Assert.Equal(expected, CloseDecision.For(CloseReason.Window, setting, state));

    [Fact]
    public void Window_WithoutATray_AsksInsteadOfHiding()
    {
        foreach (var setting in new[] { KeepRunningWhileWorkRemains, AlwaysKeepRunning })
        {
            foreach (var state in new[] { Items, Backup, Restore, Undo })
            {
                Assert.Equal(CloseAction.Ask, CloseDecision.For(CloseReason.Window, setting, state with { CanHide = false }));
            }

            Assert.Equal(CloseAction.Quit, CloseDecision.For(CloseReason.Window, setting, Idle with { CanHide = false }));
        }
    }

    [Fact]
    public void Exit_AsksOnlyWithAskAndWork_AndNeverHidesByItself()
    {
        foreach (var setting in EverySetting)
        {
            Assert.Equal(CloseAction.Quit, CloseDecision.For(CloseReason.Exit, setting, Idle));
            Assert.Equal(setting == Ask ? CloseAction.Ask : CloseAction.Quit, CloseDecision.For(CloseReason.Exit, setting, Items));
            Assert.Equal(setting == Ask ? CloseAction.Ask : CloseAction.Quit, CloseDecision.For(CloseReason.Exit, setting, Undo));
            Assert.Equal(setting == Ask ? CloseAction.Ask : CloseAction.AskAboutBackup, CloseDecision.For(CloseReason.Exit, setting, Backup));
        }
    }

    [Fact]
    public void TrayQuit_AsksOnlyAboutABackup()
    {
        foreach (var setting in EverySetting)
        {
            foreach (var state in new[] { Idle, Items, Restore, Undo })
            {
                Assert.Equal(CloseAction.Quit, CloseDecision.For(CloseReason.TrayQuit, setting, state));
            }

            Assert.Equal(CloseAction.AskAboutBackup, CloseDecision.For(CloseReason.TrayQuit, setting, Backup));
        }
    }

    [Theory]
    [InlineData(CloseReason.Confirmed)]
    [InlineData(CloseReason.SystemShutdown)]
    public void ConfirmedQuitAndSystemShutdown_AlwaysQuit(CloseReason reason)
    {
        foreach (var setting in EverySetting)
        {
            foreach (var state in new[] { Idle, NoLibrary, Items, Backup, Restore, Undo })
            {
                Assert.Equal(CloseAction.Quit, CloseDecision.For(reason, setting, state));
            }
        }
    }
}
