using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Notifications;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.UseCases.Common.Notifications;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Tests.Notifications;

/// <summary>
/// Tests for the unread count, the bell and the notification panel's view model, and for the toasts while the panel
/// is open (E15-S02-T02, D1345 to D1349).
/// </summary>
public sealed class NotificationPanelTests
{
    private const string Command = "test.run";

    private readonly InMemorySettingsStore settings = new();
    private readonly ManualClock clock = new();
    private readonly InMemoryNotificationHistoryStore store = new();
    private readonly FakeBrowserSession session = new(open: false);
    private readonly NotificationPanelState state = new();
    private readonly TestCommands testCommands = new();
    private readonly NotificationHistory history;
    private readonly NotificationService service;
    private readonly CommandRegistry commands;
    private readonly ToastHostViewModel toasts;
    private readonly NotificationBellViewModel bell;
    private readonly NotificationPanelViewModel panel;
    private readonly InMemoryMediaFileSource files = new();

    public NotificationPanelTests()
    {
        history = new NotificationHistory(store, session, clock, NullLogger<NotificationHistory>.Instance);
        service = new NotificationService(settings, action => action(), history);
        commands = new CommandRegistry([testCommands, new NotificationCommands(state)], TestLocalizer.EnUs(), new FakeCapabilityGate());
        var jobs = new JobNotifications(new FakeJobProgress(), service, TestLocalizer.EnUs());
        toasts = new ToastHostViewModel(service, commands, clock, jobs, action => action(), panel: state);
        bell = new NotificationBellViewModel(history, state, commands, TestLocalizer.EnUs(), action => action());
        panel = new NotificationPanelViewModel(
            history,
            state,
            commands,
            new NotificationActionRunner(commands),
            TestLocalizer.EnUs(),
            clock,
            files,
            post: action => action());
    }

    [Fact]
    public void TheCount_FollowsNewEntries_AndTheSameKeyCountsOnce()
    {
        Assert.False(bell.HasUnread);
        Assert.Equal("Notifications", bell.AccessibleName);

        Add("Import finished", key: "import");
        Add("Import finished again", key: "import");
        Add("Analysis finished");

        Assert.Equal(2, bell.Count);
        Assert.Equal("2 unread notifications", bell.ToolTip);
        Assert.Equal("2 unread notifications", bell.AccessibleName);
    }

    [Theory]
    [InlineData(NotificationSeverity.Success, false, false, "1 unread notification")]
    [InlineData(NotificationSeverity.Warning, true, false, "1 unread notification, 1 warning")]
    [InlineData(NotificationSeverity.Error, false, true, "1 unread notification, 1 error")]
    public void TheBell_SaysWhatIsUnread(NotificationSeverity severity, bool warning, bool error, string name)
    {
        Add("a", severity);

        Assert.Equal(warning, bell.HasWarning);
        Assert.Equal(error, bell.HasError);
        Assert.Equal(name, bell.AccessibleName);
    }

    [Fact]
    public void AnError_CountsBeforeAWarning()
    {
        Add("a", NotificationSeverity.Warning);
        Add("b", NotificationSeverity.Error);
        Add("c", NotificationSeverity.Error);

        Assert.False(bell.HasWarning);
        Assert.Equal("3 unread notifications, 2 errors", bell.ToolTip);
    }

    [Theory]
    [InlineData(99, "99")]
    [InlineData(100, "99+")]
    public void TheCount_IsShownUpTo99(int entries, string text)
    {
        for (var i = 0; i < entries; i++)
        {
            Add($"{i}");
        }

        Assert.Equal(text, bell.CountText);
    }

    [Fact]
    public void AToastThatGoesByItself_StaysCounted_AndOneThatIsClosedDoesNot()
    {
        Add("a");
        Add("b");

        toasts.Toasts[0].Dismiss();
        Assert.Equal(1, bell.Count);

        clock.Advance(ToastViewModel.AutoDismissAfter);
        Assert.Empty(toasts.Toasts);
        Assert.Equal(1, bell.Count);
    }

    [Fact]
    public async Task AToastsButton_MarksItRead()
    {
        Add("a", action: new NotificationAction("Run", Command));

        await toasts.Toasts[0].RunActionCommand.ExecuteAsync(null);

        Assert.Equal(1, testCommands.Runs);
        Assert.False(bell.HasUnread);
    }

    [Fact]
    public void InformationalMessagesOff_StillCountTheResult()
    {
        settings.SetValue(KnownSettings.InformationalNotifications, false);

        Add("a");

        Assert.Empty(toasts.Toasts);
        Assert.Equal(1, bell.Count);
    }

    [Fact]
    public void OpeningThePanel_ReadsAll_AndKeepsTheMarkUntilItCloses()
    {
        Add("old");
        history.MarkAllRead();
        Add("new");

        state.IsOpen = true;

        Assert.False(bell.HasUnread);
        Assert.Equal([("new", true), ("old", false)], panel.Rows.Select(row => (row.Message, row.IsMarked)));

        state.IsOpen = false;
        state.IsOpen = true;

        Assert.DoesNotContain(panel.Rows, row => row.IsMarked);
    }

    [Fact]
    public void WhatArrivesWhileThePanelIsOpen_IsRead_AndMarked()
    {
        state.IsOpen = true;

        Add("new");

        Assert.False(bell.HasUnread);
        Assert.True(Assert.Single(panel.Rows).IsMarked);
    }

    [Fact]
    public void TheSameKeyWhileOpen_MovesToTheTop_AsOneEntry()
    {
        Add("first", key: "a");
        Add("second");
        state.IsOpen = true;

        Add("third", key: "a");

        Assert.Equal(["third", "second"], panel.Rows.Select(row => row.Message));
    }

    [Fact]
    public void RemovingAndClearing_OfferOneUndo_ForAllOfThem()
    {
        foreach (var message in new[] { "a", "b", "c" })
        {
            Add(message);
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        state.IsOpen = true;

        panel.Rows[0].RemoveCommand.Execute(null);
        Assert.Equal("Removed.", panel.RemovedText);

        panel.ClearAllCommand.Execute(null);
        Assert.Equal("Cleared 3 notifications.", panel.RemovedText);
        Assert.True(panel.IsEmpty);
        Assert.False(panel.ShowsHint);
        Assert.False(panel.ClearAllCommand.CanExecute(null));

        panel.UndoCommand.Execute(null);

        Assert.Equal(["c", "b", "a"], panel.Rows.Select(row => row.Message));
        Assert.Null(panel.RemovedText);
        Assert.False(bell.HasUnread);
    }

    [Fact]
    public void ClearingOne_SaysSo_AndTheLineGoesWhenThePanelCloses()
    {
        Add("a");
        state.IsOpen = true;

        panel.ClearAllCommand.Execute(null);
        Assert.Equal("Cleared 1 notification.", panel.RemovedText);

        state.IsOpen = false;
        state.IsOpen = true;

        Assert.Null(panel.RemovedText);
        Assert.True(panel.ShowsHint);
    }

    [Fact]
    public void AnUndoOfAnUnreadEntry_CountsNothing_AsThePanelShowsIt()
    {
        state.IsOpen = true;
        Add("a");
        panel.Rows[0].RemoveCommand.Execute(null);
        Assert.False(bell.HasUnread);

        panel.UndoCommand.Execute(null);

        Assert.False(bell.HasUnread);
        Assert.Single(panel.Rows);
    }

    [Fact]
    public async Task ALibrarySwitch_ShowsThatLibrarysEntries_AndTheApps()
    {
        await history.StartAsync();
        await session.SetCurrentAsync(new FakeBrowserSession().Current);
        var first = session.Current;
        Add("first library");
        service.Notify(new Notification("about the app", NotificationSeverity.Warning) { IsAboutApp = true });
        Assert.Equal(2, bell.Count);

        await session.SetCurrentAsync(new FakeBrowserSession().Current);
        await history.RefreshAsync();
        Assert.Equal(1, bell.Count);

        await session.SetCurrentAsync(null);
        await history.RefreshAsync();
        state.IsOpen = true;
        Assert.Equal(["about the app"], panel.Rows.Select(row => row.Message));
        state.IsOpen = false;

        await session.SetCurrentAsync(first);
        await history.RefreshAsync();
        Assert.Equal(1, bell.Count);
    }

    [Fact]
    public async Task WhatASecondRunningCopyAdds_IsCountedAtTheNextLook()
    {
        var other = new NotificationHistory(store, new FakeBrowserSession(open: false), clock, NullLogger<NotificationHistory>.Instance);
        other.Add(new Notification("from the other window", NotificationSeverity.Warning));
        await other.FlushAsync();
        Assert.False(bell.HasUnread);

        await history.RefreshAsync();

        Assert.Equal(1, bell.Count);

        state.IsOpen = true;
        Assert.False(bell.HasUnread);
        Assert.Single(panel.Rows);
    }

    [Fact]
    public void Entries_AreGroupedByDay_AndNamed()
    {
        Add("oldest.", NotificationSeverity.Error);
        clock.Advance(TimeSpan.FromDays(1));
        Add("older");
        clock.Advance(TimeSpan.FromDays(1));
        Add("new", NotificationSeverity.Warning);
        Add("newest", NotificationSeverity.Info);
        state.IsOpen = true;

        Assert.Equal(
            ["Today", null, "Yesterday", clock.GetUtcNow().AddDays(-2).ToString("D", System.Globalization.CultureInfo.CurrentCulture)],
            panel.Rows.Select(row => row.DayHeader));
        var row = panel.Rows[1];
        Assert.Equal($"Unread. Warning. new. Today, {row.Time}.", row.AccessibleName);
        Assert.StartsWith("Unread. Error. oldest. ", panel.Rows[3].AccessibleName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APanelButton_ClosesThePanel_AndRuns()
    {
        Add("a", action: new NotificationAction("Run", Command));
        state.IsOpen = true;

        await Assert.Single(panel.Rows[0].Actions).RunCommand.ExecuteAsync(null);

        Assert.False(state.IsOpen);
        Assert.Equal(1, testCommands.Runs);
        Assert.False(bell.HasUnread);
    }

    [Fact]
    public void ADisabledCommand_ShowsItsReason_AndAnUnknownOneHasNoButton()
    {
        testCommands.Reason = "Open a library first.";
        Add("a", action: new NotificationAction("Run", Command), second: new NotificationAction("Gone", "no.such"));
        state.IsOpen = true;

        var button = Assert.Single(panel.Rows[0].Actions);
        Assert.Equal("Open a library first.", button.DisabledReason);
        Assert.False(button.RunCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "The file no longer exists.")]
    public async Task ShowInFolder_IsOff_WhenTheFileIsGone(bool exists, string? reason)
    {
        if (exists)
        {
            files.Write("backup.zip", 1, clock.GetUtcNow());
        }

        Add("a", action: NotificationAction.ShowFile("Show in folder", Path.Combine(Path.GetTempPath(), "backup.zip")));
        state.IsOpen = true;
        await panel.FileCheck;

        Assert.Equal(reason, Assert.Single(panel.Rows[0].Actions).DisabledReason);
    }

    [Fact]
    public void WhileOpen_KeptToastsGoIntoThePanel_AndOthersStay()
    {
        var closed = 0;
        service.Notify(new Notification("kept", NotificationSeverity.Error) { Closed = () => closed++ });
        service.Info("Search saved");

        state.IsOpen = true;

        Assert.Equal(["Search saved"], toasts.Toasts.Select(toast => toast.Message));
        Assert.Equal(0, closed);

        Add("arrives");
        Assert.Single(toasts.Toasts);

        state.IsOpen = false;
        Add("after");
        Assert.Equal(["Search saved", "after"], toasts.Toasts.Select(toast => toast.Message));
    }

    [Fact]
    public void OpeningThePanel_DropsKeptToastsThatWait_AndShowsTheOthers()
    {
        for (var i = 0; i < ToastHostViewModel.MaxVisible; i++)
        {
            Add($"error {i}", NotificationSeverity.Error);
        }

        Add("kept waiting", NotificationSeverity.Error);
        service.Notify(new Notification("direct answer", NotificationSeverity.Warning) { Kept = false });
        Assert.Equal(2, toasts.WaitingCount);

        state.IsOpen = true;

        Assert.Equal(0, toasts.WaitingCount);
        Assert.Equal(["direct answer"], toasts.Toasts.Select(toast => toast.Message));
    }

    private void Add(
        string message,
        NotificationSeverity severity = NotificationSeverity.Success,
        string? key = null,
        NotificationAction? action = null,
        NotificationAction? second = null) =>
        service.Notify(new Notification(message, severity, action) { Kept = true, Key = key, SecondAction = second });

    private sealed class TestCommands : ICommandContributor
    {
        public int Runs { get; private set; }

        public string? Reason { get; set; }

        public void Register(CommandRegistry registry) =>
            registry.Add(new AppCommand(Command, CommandGroups.View, 1, "Notifications_Title", () => Runs++) { WhyDisabled = () => Reason });
    }
}
