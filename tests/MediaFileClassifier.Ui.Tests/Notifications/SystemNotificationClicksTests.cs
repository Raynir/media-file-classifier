using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Notifications;
using MediaFileClassifier.Testing.Notifications;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Shell.Tray;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Tests.Notifications;

/// <summary>
/// Tests for what a click on a Windows notification opens (E15-S03-T02), with real libraries and a fake Windows.
/// </summary>
public sealed class SystemNotificationClicksTests : IAsyncDisposable
{
    private readonly FakeSystemNotifications system = new();
    private readonly FakeAppPresence presence = new();
    private readonly List<string> ran = [];
    private readonly TestServices app;

    public SystemNotificationClicksTests() => app = TestServices.Build(fullStack: true, services =>
    {
        services.AddSingleton<ISystemNotifications>(system);
        services.AddSingleton<IAppPresence>(presence);
    });

    private ILibrarySession Session => app.Services.GetRequiredService<ILibrarySession>();

    private INotificationHistory History => app.Services.GetRequiredService<INotificationHistory>();

    private NotificationPanelState Panel => app.Services.GetRequiredService<NotificationPanelState>();

    public ValueTask DisposeAsync() => app.DisposeAsync();

    [Fact]
    public Task AClick_BringsTheAppToTheFront_OpensTheView_AndMarksItRead() => TestApp.RunAsync(async () =>
    {
        var clicks = await StartAsync("Family");
        presence.Set(AppPresenceState.InBackground);
        var entry = Add("Imported", Show);

        Assert.True(system.Click(new(entry.Id, entry.Library!.Directory, null), onlyIfLibraryIsOpen: true));
        await FollowedAsync(clicks);

        Assert.Equal(1, presence.BroughtToFront);
        Assert.Equal([NavigationCommands.ShowRecentlyImported], ran);
        Assert.False(Panel.IsOpen);
        Assert.True(Assert.Single(History.Entries).IsRead);
    });

    [Fact]
    public Task AClickOnAnythingElse_OpensThePanelAtItsEntry() => TestApp.RunAsync(async () =>
    {
        var clicks = await StartAsync("Family");
        var entry = Add("Couldn't back up", new NotificationAction("Log", "test.other") { IsLasting = true });
        Add("Later");

        system.Click(new(entry.Id, null, null));
        await FollowedAsync(clicks);

        Assert.True(Panel.IsOpen);
        Assert.Equal(entry.Id, Panel.FocusedEntry);
        Assert.Empty(ran);
    });

    [Theory]
    [InlineData(0, NavigationCommands.ShowRecentlyImported)]
    [InlineData(1, "test.other")]
    [InlineData(7, NavigationCommands.ShowRecentlyImported)]
    [InlineData(-1, NavigationCommands.ShowRecentlyImported)]
    public Task AButton_RunsItsCommand_AndAnUnknownOneIsAClickOnTheNotification(int button, string expected) => TestApp.RunAsync(async () =>
    {
        var clicks = await StartAsync("Family");
        var entry = Add("Imported", Show, new NotificationAction("Other", "test.other") { IsLasting = true });

        system.Click(new(entry.Id, null, button));
        await FollowedAsync(clicks);

        Assert.Equal([expected], ran);
    });

    [Fact]
    public Task ShowInFolder_LeavesTheAppWhereItIs() => TestApp.RunAsync(async () =>
    {
        var clicks = await StartAsync("Family");
        presence.Set(AppPresenceState.InBackground);
        var entry = Add("Backed up", NotificationAction.ShowFile("Show in folder", Path.Combine(app.Root, "a.zip")));

        system.Click(new(entry.Id, null, 0));
        await FollowedAsync(clicks);

        Assert.Equal(0, presence.BroughtToFront);
        Assert.False(Panel.IsOpen);
        Assert.True(Assert.Single(History.Entries).IsRead);
    });

    [Fact]
    public Task AClickForAnotherLibrary_IsLeftToItsCopyFirst_ThenSwitches() => TestApp.RunAsync(async () =>
    {
        var clicks = await StartAsync("First");
        var entry = Add("Imported", Show);
        await CreateAsync("Second");
        SystemNotificationClick click = new(entry.Id, entry.Library!.Directory, null);

        Assert.False(system.Click(click, onlyIfLibraryIsOpen: true));
        Assert.Equal(0, presence.BroughtToFront);

        Assert.True(system.Click(click));
        await FollowedAsync(clicks);

        Assert.Equal(entry.Library.Id, Session.Current!.Library.Id);
        Assert.Equal([NavigationCommands.ShowRecentlyImported], ran);
        Assert.True(History.Entries.Single(one => one.Id == entry.Id).IsRead);
    });

    [Fact]
    public Task AClickWhileAnotherLibraryOpens_WaitsAndSwitchesBack() => TestApp.RunAsync(async () =>
    {
        await CreateAsync("Second");
        var second = Session.Current!.Layout.RootDirectory;
        var clicks = await StartAsync("First");
        var entry = Add("Imported", Show);
        var opening = app.Services.GetRequiredService<LibraryOpener>().OpenAsync(second);

        system.Click(new(entry.Id, entry.Library!.Directory, null));
        await FollowedAsync(clicks);
        await opening;

        Assert.Equal(entry.Library.Id, Session.Current!.Library.Id);
        Assert.Equal([NavigationCommands.ShowRecentlyImported], ran);
    });

    [Fact]
    public Task AClickWhileLeavingIsAsked_WaitsForTheAnswerAndTheSwitch() => TestApp.RunAsync(async () =>
    {
        await CreateAsync("Second");
        var second = Session.Current!.Layout.RootDirectory;
        var clicks = await StartAsync("First");
        var entry = Add("Imported", Show);
        var answer = new TaskCompletionSource<UnsavedChangesChoice>();
        var guard = app.Services.GetRequiredService<UnsavedChangesGuard>();
        guard.Ask = _ => answer.Task;
        using var editor = guard.Register(new DirtyEditor());
        var opening = app.Services.GetRequiredService<LibraryOpener>().OpenAsync(second);

        system.Click(new(entry.Id, entry.Library!.Directory, null));
        await TestWait.UntilAsync(() => presence.BroughtToFront == 1, () => "the app didn't come to the front");
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
        Assert.Empty(ran);

        answer.SetResult(UnsavedChangesChoice.Discard);
        await FollowedAsync(clicks);
        await opening;

        Assert.Equal(entry.Library.Id, Session.Current!.Library.Id);
        Assert.Equal([NavigationCommands.ShowRecentlyImported], ran);
    });

    [Fact]
    public Task ALibraryThatIsGone_SaysSo_AndOpensNoView() => TestApp.RunAsync(async () =>
    {
        var clicks = await StartAsync("Family");
        string? failure = null;
        app.Services.GetRequiredService<LibraryOpener>().Failed += (_, message) => failure = message;
        var open = Session.Current;
        var gone = new NotificationLibrary(Domain.Identity.Id<Domain.Libraries.Library>.New(), Path.Combine(app.Root, "Gone.mfc"));
        var entry = History.Add(new Notification("Imported", NotificationSeverity.Success, Show) { Kept = true, Library = gone }).Entry!;

        Assert.True(system.Click(new(entry.Id, gone.Directory, null)));
        await FollowedAsync(clicks);

        Assert.StartsWith("Gone couldn't be opened.", failure, StringComparison.Ordinal);
        Assert.Same(open, Session.Current);
        Assert.Empty(ran);
        Assert.False(Panel.IsOpen);
    });

    [Fact]
    public Task AnEntryThatIsGone_OnlyShowsTheApp_WhateverLibraryTheClickNames() => TestApp.RunAsync(async () =>
    {
        var clicks = await StartAsync("Family");
        var open = Session.Current;

        Assert.True(system.Click(new(Guid.NewGuid(), Path.Combine(app.Root, "Other.mfc"), 0)));
        await FollowedAsync(clicks);
        Assert.True(system.Click(new(null, null, null)));
        await FollowedAsync(clicks);

        Assert.Equal(2, presence.BroughtToFront);
        Assert.Same(open, Session.Current);
        Assert.Empty(ran);
        Assert.False(Panel.IsOpen);
    });

    [Fact]
    public Task WithADialogOpen_OnlyTheLastClickOpensItsView_OnceItIsClosed() => TestApp.RunAsync(async () =>
    {
        var clicks = await StartAsync("Family");
        var first = Add("Couldn't back up");
        var second = Add("Imported", Show);
        var dialog = new TaskCompletionSource();
        presence.NoDialog = dialog.Task;

        system.Click(new(first.Id, null, null));
        await TestWait.UntilAsync(() => presence.BroughtToFront == 1, () => "the app didn't come to the front");
        var following = clicks.Following;
        system.Click(new(second.Id, null, null));
        await TestWait.UntilAsync(() => presence.BroughtToFront == 2, () => "the app didn't come to the front");
        Assert.Empty(ran);

        dialog.SetResult();
        await following;
        await clicks.Following;

        Assert.Equal([NavigationCommands.ShowRecentlyImported], ran);
        Assert.False(Panel.IsOpen);
    });

    [Fact]
    public Task ACopyThatQuits_LeavesTheClickToTheNextOne() => TestApp.RunAsync(async () =>
    {
        await StartAsync("Family");
        app.Services.GetRequiredService<WindowTray>().IsQuitting = true;

        Assert.False(system.Click(new(null, null, null)));
    });

    [Fact]
    public Task TheClickThatStartedTheApp_OpensItsLibraryInsteadOfTheLast_ThenItsView() => TestApp.RunAsync(async () =>
    {
        await CreateAsync("First");
        var entry = Add("Imported", Show);
        await CreateAsync("Last");
        await Session.SetCurrentAsync(null);
        system.StartupClick = new(entry.Id, null, null);
        var clicks = NewClicks();
        var shell = app.Services.GetRequiredService<LibraryShell>();
        shell.StartupLibrary = clicks.FindStartupLibraryAsync;

        shell.Start();
        await clicks.StartAfterAsync(shell.Started);

        Assert.Equal(entry.Library!.Id, Session.Current!.Library.Id);
        Assert.Equal([NavigationCommands.ShowRecentlyImported], ran);
        Assert.Equal(0, presence.BroughtToFront);
    });

    [Fact]
    public Task AStartupClickWhoseEntryIsGone_OpensTheLastLibrary() => TestApp.RunAsync(async () =>
    {
        await CreateAsync("Last");
        var last = Session.Current!.Library.Id;
        await Session.SetCurrentAsync(null);
        system.StartupClick = new(Guid.NewGuid(), Path.Combine(app.Root, "Other.mfc"), null);
        var clicks = NewClicks();
        var shell = app.Services.GetRequiredService<LibraryShell>();
        shell.StartupLibrary = clicks.FindStartupLibraryAsync;

        shell.Start();
        await clicks.StartAfterAsync(shell.Started);

        Assert.Equal(last, Session.Current!.Library.Id);
        Assert.Empty(ran);
        Assert.False(Panel.IsOpen);
    });

    private static NotificationAction Show => new("Show", NavigationCommands.ShowRecentlyImported) { IsLasting = true };

    // The click is posted, so what follows it starts a moment later.
    private static async Task FollowedAsync(SystemNotificationClicks clicks)
    {
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
        await clicks.Following;
    }

    private async Task<SystemNotificationClicks> StartAsync(string library)
    {
        await CreateAsync(library);
        return NewClicks();
    }

    private async Task CreateAsync(string name)
    {
        await app.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand(name, app.Root), TestContext.Current.CancellationToken);
        Assert.Equal(name, Session.Current?.Library.Name);
    }

    private NotificationEntry Add(string message, NotificationAction? action = null, NotificationAction? second = null) =>
        History.Add(new Notification(message, NotificationSeverity.Success, action) { Kept = true, SecondAction = second }).Entry!;

    private SystemNotificationClicks NewClicks()
    {
        var commands = new CommandRegistry([], TestLocalizer.EnUs(), new FakeCapabilityGate());
        foreach (var id in new[] { NavigationCommands.ShowRecentlyImported, "test.other" })
        {
            commands.Add(new AppCommand(id, CommandGroups.Help, 1, "App_Title", () => ran.Add(id)));
        }

        var services = app.Services;
        return new SystemNotificationClicks(
            system,
            presence,
            services.GetRequiredService<WindowTray>(),
            Session,
            History,
            services.GetRequiredService<LibraryOpener>(),
            Panel,
            new NotificationActionRunner(commands),
            new ManualClock(),
            NullLogger<SystemNotificationClicks>.Instance);
    }

    private sealed class DirtyEditor : IStagedEditor
    {
        public bool HasUnsavedChanges { get; private set; } = true;

        public string Description => "Tags";

        public Task<bool> SaveAsync() => Task.FromResult(true);

        public void Discard() => HasUnsavedChanges = false;
    }
}
