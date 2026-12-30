using Avalonia.Threading;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.Libraries;
using MediaFileClassifier.UseCases.Analysis.AutoAnalyze;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediaFileClassifier.UseCases.Libraries.GetLibraryStatistics;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.LibraryPackages.WaitingImport;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Libraries;

public sealed class LibrarySwitcherTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task List_ShowsTheOpenLibraryFirst_AndUpdatesWhenOneIsAddedRemovedAndPutBack() => RunAsync(async context =>
    {
        var switcher = context.Switcher;
        await context.OpenListAsync();

        Assert.Equal(["Archive", "Family"], switcher.Rows.Select(row => row.Name));
        Assert.True(switcher.Rows[0].IsOpen);
        Assert.False(switcher.Rows[0].CanRemove);
        Assert.False(switcher.Rows[0].CanOpen);

        await context.Sender.Send(new CreateLibraryCommand("Third", context.App.Root), Token);
        await context.WaitForRowsAsync("Third", "Archive", "Family");

        var family = switcher.Rows.Single(row => row.Name == "Family");
        await family.RemoveCommand.ExecuteAsync(null);
        await context.WaitForRowsAsync("Third", "Archive");
        var removed = Assert.Single(context.Toasts, toast => toast.Action?.CommandId == LibrarySwitcherCommands.UndoRemove);
        Assert.False(removed.IsKept);
        Assert.Contains("Family", removed.Message, StringComparison.Ordinal);

        await context.Notices.UndoRemoveAsync();
        await context.WaitForRowsAsync("Third", "Archive", "Family");
    });

    [Fact]
    public Task Picking_AnotherLibrary_SwitchesAndClosesTheList_AndTheShellIsDisabledMeanwhile() => RunAsync(async context =>
    {
        var switcher = context.Switcher;
        var shell = context.App.Services.GetRequiredService<MainWindowViewModel>();
        var opener = context.App.Services.GetRequiredService<LibraryOpener>();
        var seen = new List<(bool Switching, string Text)>();
        opener.IsOpeningChanged += (_, _) => seen.Add((shell.IsSwitching, switcher.ButtonText));
        await context.OpenListAsync();

        await switcher.OpenAsync(switcher.Rows.Single(row => row.Name == "Family"));

        Assert.False(switcher.IsListOpen);
        Assert.Equal("Family", switcher.ButtonText);
        Assert.Equal(context.Family, context.Session.Current!.Layout.RootDirectory);
        Assert.Equal([(true, "Opening Family…"), (false, "Family")], seen);
    });

    [Fact]
    public Task FilesDroppedWhileALibraryOpens_GoIntoNeither() => RunAsync(async context =>
    {
        var photo = Path.Combine(Directory.CreateDirectory(Path.Combine(context.App.Root, "source")).FullName, "dropped.jpg");
        await File.WriteAllBytesAsync(photo, [0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, 0xFF, 0xD9], Token);
        var drops = context.App.Services.GetRequiredService<DropImportViewModel>();
        Task? drop = null;
        var accepted = true;
        context.Opener.IsOpeningChanged += (_, _) =>
        {
            if (context.Opener.IsOpening && drop is null)
            {
                accepted = drops.CanAccept;
                drop = drops.DropAsync([new DroppedPath(photo, IsFolder: false)]);
            }
        };
        await context.OpenListAsync();

        await context.Switcher.OpenAsync(context.Switcher.Rows.Single(row => row.Name == "Family"));
        await drop!;

        Assert.False(accepted);
        Assert.Equal(0, (await context.Sender.Send(new GetLibraryStatisticsQuery(), Token))!.Images);
        await context.OpenListAsync();
        await context.Switcher.OpenAsync(context.Switcher.Rows.Single(row => row.Name == "Archive"));
        Assert.Equal(0, (await context.Sender.Send(new GetLibraryStatisticsQuery(), Token))!.Images);
        Assert.True(drops.CanAccept);
    });

    [Fact]
    public Task AMissingLibrary_SaysSo_AndTryAgainOpensItOnceItIsBack() => RunAsync(async context =>
    {
        var away = context.Family + ".away";
        Directory.Move(context.Family, away);
        await context.OpenListAsync();
        var row = context.Switcher.Rows.Single(row => row.Name == "Family");

        Assert.Equal(LibraryOpenError.NotFound, row.Problem);
        Assert.False(row.CanDelete);
        Assert.False(row.CanShowInFolder);
        Assert.True(row.CanFindFolder);
        Assert.True(row.CanRemoveInline);
        Assert.Contains("unavailable", row.AccessibleName, StringComparison.Ordinal);

        Directory.Move(away, context.Family);
        await row.TryAgainCommand.ExecuteAsync(null);

        Assert.Equal(context.Family, context.Session.Current!.Layout.RootDirectory);
        Assert.False(context.Switcher.IsListOpen);
    });

    [Theory]
    [InlineData(LibraryOpenError.NotALibrary, false, true, true, false)]
    [InlineData(LibraryOpenError.NewerVersion, false, false, false, true)]
    [InlineData(LibraryOpenError.InUse, true, false, false, false)]
    public Task ALibraryThatCannotBeOpened_SaysWhy_OnItsRow_WithItsActions(
        LibraryOpenError error, bool tryAgain, bool findFolder, bool remove, bool checkForUpdates) => RunAsync(async context =>
    {
        var database = Path.Combine(context.Family, "library.db");
        using var lockHeld = error == LibraryOpenError.InUse
            ? new FileStream(Path.Combine(context.Family, "library.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)
            : null;
        if (error == LibraryOpenError.NotALibrary)
        {
            await File.WriteAllTextAsync(database, "not a database", Token);
        }
        else if (error == LibraryOpenError.NewerVersion)
        {
            await using var connection = new SqliteConnection($"Data Source={database};Pooling=False");
            await connection.OpenAsync(Token);
            await using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO schema_version (MigrationId, ProductVersion) VALUES ('99999999999999_Later', '99.0')";
            await command.ExecuteNonQueryAsync(Token);
        }

        await context.OpenListAsync();
        var row = context.Switcher.Rows.Single(row => row.Name == "Family");

        await row.OpenCommand.ExecuteAsync(null);

        Assert.Equal(error, row.Problem);
        Assert.True(context.Switcher.IsListOpen);
        Assert.Equal(context.Archive, context.Session.Current!.Layout.RootDirectory);
        Assert.Equal(
            (tryAgain, findFolder, remove, checkForUpdates),
            (row.CanTryAgain, row.CanFindFolder, row.CanRemoveInline, row.CanCheckForUpdates));
        Assert.Contains(row.Reason!, row.AccessibleName, StringComparison.Ordinal);
    });

    [Fact]
    public Task AFailedOpen_AfterTheListWasClosed_IsToldInAToast() => RunAsync(async context =>
    {
        await context.OpenListAsync();
        var row = context.Switcher.Rows.Single(row => row.Name == "Family");
        Directory.Move(context.Family, context.Family + ".away");

        // The question about lost work closes the list, as clicking elsewhere would.
        context.App.Services.GetRequiredService<LeaveLibraryGuard>().AskAboutLostWork = _ =>
        {
            context.Switcher.IsListOpen = false;
            return Task.FromResult(true);
        };
        using var backup = context.App.Services.GetRequiredService<LibraryWorkRegistry>().Begin(context.Session.Current!, LibraryWorkKind.Backup, Token);
        using var ended = backup.Token.Register(backup.Dispose);

        await context.Switcher.OpenAsync(row);

        var toast = Assert.Single(context.Toasts, toast => toast.Severity == NotificationSeverity.Warning);
        Assert.Equal(LibrarySwitcherCommands.Switch, toast.Action!.CommandId);
        Assert.Contains("Family couldn't be opened", toast.Message, StringComparison.Ordinal);
        Assert.True(toast.IsKept);
        Assert.True(toast.IsAboutApp);
        Assert.True(toast.Action.CanBeSaved);
        Assert.EndsWith("Archive.mfc", context.Session.Current!.Layout.RootDirectory, StringComparison.Ordinal);
    });

    [Fact]
    public Task FindFolder_OfAMovedLibrary_ReplacesItsPathAndOpensIt() => RunAsync(async context =>
    {
        var moved = Path.Combine(context.App.Root, "Moved", "Family.mfc");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        Directory.Move(context.Family, moved);
        context.Platform.Folders.Enqueue(new FolderHandle(moved, moved));
        await context.OpenListAsync();

        await context.Switcher.Rows.Single(row => row.Name == "Family").FindFolderCommand.ExecuteAsync(null);

        Assert.Equal(moved, context.Session.Current!.Layout.RootDirectory);
        await context.OpenListAsync();
        Assert.Equal(moved, context.Switcher.Rows.Single(row => row.Name == "Family").Path);
        Assert.Equal(2, context.Switcher.Rows.Count);
    });

    [Fact]
    public Task FindFolder_WithAnotherLibrary_SaysWhich_AndOpenItAnywayAddsItsOwnRow() => RunAsync(async context =>
    {
        await context.Sender.Send(new CreateLibraryCommand("Third", context.App.Root), Token);
        var third = context.Session.Current!.Layout.RootDirectory;
        await context.Opener.OpenAsync(context.Archive);
        await context.Notices.RemoveAsync(third);
        Directory.Move(context.Family, context.Family + ".away");
        context.Platform.Folders.Enqueue(new FolderHandle(third, third));
        await context.OpenListAsync();
        var row = context.Switcher.Rows.Single(row => row.Name == "Family");

        await row.FindFolderCommand.ExecuteAsync(null);

        row = context.Switcher.Rows.Single(row => row.Name == "Family");
        Assert.Equal("Third", row.OtherName);
        Assert.Equal(context.Archive, context.Session.Current!.Layout.RootDirectory);

        await row.OpenOtherCommand.ExecuteAsync(null);

        Assert.Equal(third, context.Session.Current!.Layout.RootDirectory);
        await context.OpenListAsync();
        Assert.Equal(["Third", "Archive", "Family"], context.Switcher.Rows.Select(item => item.Name));
    });

    [Fact]
    public Task LeavingWorkToContinue_ShowsAToastWithSwitchBack() => RunAsync(async context =>
    {
        var scheduler = context.App.Services.GetRequiredService<IJobSystem>().Current!;
        context.App.Services.GetRequiredService<AutoAnalyzeBatcher>().Add(scheduler, Id<MediaItem>.New());

        await context.Opener.OpenAsync(context.Family);

        var toast = Assert.Single(context.Toasts, toast => toast.Action?.CommandId == LibrarySwitcherCommands.SwitchBack);
        Assert.Equal("1 item in Archive will continue when you open it again.", toast.Message);
        Assert.True(toast.AlwaysShow);
        Assert.Equal(context.Archive, context.Notices.PreviousDirectory);
    });

    [Fact]
    public Task AWaitingImport_StaysInAToast_AndResumeLetsProcessingRun() => RunAsync(async context =>
    {
        var scheduler = context.App.Services.GetRequiredService<IJobSystem>().Current!;
        scheduler.Pause();
        scheduler.PausePool(ResourcePool.Io);

        context.Notices.Opened(left: null, new WaitingMetadataImport(Id<ProcessingJob>.New(), "package.zip", IsJobPaused: false));

        var toast = Assert.Single(context.Toasts, toast => toast.Action?.CommandId == LibrarySwitcherCommands.ResumeImport);
        Assert.True(toast.Sticky);
        Assert.Equal(NotificationSeverity.Warning, toast.Severity);

        await context.Notices.ResumeImportAsync();

        Assert.False(scheduler.IsPaused);
        Assert.False(scheduler.IsPoolPaused(ResourcePool.Io));
        Assert.Contains("library.waiting-import", context.Dismissed);
    });

    [Fact]
    public Task AWaitingImport_ResumedElsewhere_TakesItsToastBack() => RunAsync(async context =>
    {
        var scheduler = context.App.Services.GetRequiredService<IJobSystem>().Current!;
        scheduler.Pause();
        context.Notices.Opened(left: null, new WaitingMetadataImport(Id<ProcessingJob>.New(), "package.zip", IsJobPaused: false));
        context.Dismissed.Clear();

        scheduler.Resume();
        Dispatcher.UIThread.RunJobs();

        await TestWait.UntilAsync(() => context.Dismissed.Contains("library.waiting-import"), () => "the toast to be taken back");
    });

    [Fact]
    public Task AWaitingImport_WhoseLibraryIsClosed_TakesItsToastBack() => RunAsync(async context =>
    {
        context.App.Services.GetRequiredService<IJobSystem>().Current!.Pause();
        context.Notices.Opened(left: null, new WaitingMetadataImport(Id<ProcessingJob>.New(), "package.zip", IsJobPaused: false));
        context.Dismissed.Clear();

        await context.Session.SetCurrentAsync(null);

        await TestWait.UntilAsync(
            () =>
            {
                Dispatcher.UIThread.RunJobs();
                return context.Dismissed.Contains("library.waiting-import");
            },
            () => "the toast to be taken back");
    });

    [Fact]
    public void SwitchDialog_HasOneLineForEachKindOfLostWork() => Assert.Equal(
        string.Join(
            Environment.NewLine,
            "Exporting metadata will be cancelled.",
            "The bulk action will stop. Changes made so far are kept.",
            "Merging the imported matches will stop. Matches merged so far are kept.",
            "The backup will be cancelled."),
        SwitchLibraryPrompt.Message(new LeaveLibraryStatus(
            "folder",
            "Name",
            [LibraryWorkKind.Backup, LibraryWorkKind.BulkAction, LibraryWorkKind.MetadataExport, LibraryWorkKind.ImportMerge, LibraryWorkKind.BulkAction],
            ContinuingItems: 0)));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task DeleteDialog_OffersToJustRemove_ExceptForTheOpenLibrary(bool open) => RunAsync(async context =>
    {
        var viewModel = context.App.Services.GetRequiredService<DeleteLibraryViewModel>();

        await viewModel.LoadAsync(open ? context.Archive : context.Family, "Library");

        Assert.Equal(!open, viewModel.CanJustRemove);
        Assert.Equal(!open, viewModel.JustRemoveCommand.CanExecute(null));
    });

    private static Task RunAsync(Func<Context, Task> test) => TestApp.RunAsync(async () =>
    {
        var platform = new FakePlatformServices();
        await using var app = TestServices.Build(fullStack: true, services =>
        {
            services.AddSingleton<IPlatformServices>(platform);

            // The batcher's clock never moves, so items wait in it until the library is left, not for 2 s.
            services.AddSingleton(provider => ActivatorUtilities.CreateInstance<AutoAnalyzeBatcher>(provider, new ManualClock()));
        });
        var context = new Context(app, platform);
        await context.Sender.Send(new CreateLibraryCommand("Family", app.Root), Token);
        await context.Sender.Send(new CreateLibraryCommand("Archive", app.Root), Token);
        Dispatcher.UIThread.RunJobs();
        using var switcher = context.Switcher;
        await test(context);
    });

    private sealed class Context
    {
        public Context(TestServices app, FakePlatformServices platform)
        {
            App = app;
            Platform = platform;
            var notifications = app.Services.GetRequiredService<NotificationService>();
            notifications.Raised += (_, notification) => Toasts.Add(notification);
            notifications.Dismissed += (_, key) => Dismissed.Add(key);
        }

        public TestServices App { get; }

        public FakePlatformServices Platform { get; }

        public List<Notification> Toasts { get; } = [];

        public List<string> Dismissed { get; } = [];

        public ISender Sender => App.Services.GetRequiredService<ISender>();

        public ILibrarySession Session => App.Services.GetRequiredService<ILibrarySession>();

        public LibraryOpener Opener => App.Services.GetRequiredService<LibraryOpener>();

        public LibrarySwitchNotices Notices => App.Services.GetRequiredService<LibrarySwitchNotices>();

        public LibrarySwitcherViewModel Switcher => App.Services.GetRequiredService<LibrarySwitcherViewModel>();

        public string Family => Path.Combine(App.Root, "Family.mfc");

        public string Archive => Path.Combine(App.Root, "Archive.mfc");

        public async Task OpenListAsync()
        {
            Switcher.OpenList();
            await Switcher.Loading;
        }

        public Task WaitForRowsAsync(params string[] names) => TestWait.UntilAsync(
            () =>
            {
                Dispatcher.UIThread.RunJobs();
                return Switcher.Rows.Select(row => row.Name).SequenceEqual(names);
            },
            () => "rows were " + string.Join(", ", Switcher.Rows.Select(row => row.Name)));
    }
}
