using System.Reflection;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Notifications;
using MediaFileClassifier.Infrastructure.Notifications;
using MediaFileClassifier.Infrastructure.Paths;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Common.Notifications;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Notifications;

/// <summary>
/// Tests for the notification history on its real files (E15-S02-T01, D1345–D1348). A new <see cref="Run"/> on the same
/// folder is a restart, or a second running copy of the app.
/// </summary>
public sealed class NotificationHistoryTests : IDisposable
{
    private readonly TemporaryFolder folder = new();
    private readonly ManualClock clock = new(new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.Zero));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string AppFile => folder.Combine("notifications", "app.json");

    public void Dispose() => folder.Dispose();

    [Fact]
    public async Task ARestart_KeepsTheEntries_WithTextTimeSeverityAndReadState()
    {
        var library = LibraryProxy.Open("Family");
        var first = await StartAsync(library);
        var read = first.History.Add(Error("Analysis failed")).Entry!;
        clock.Advance(TimeSpan.FromMinutes(5));
        first.History.Add(new Notification("Import finished", NotificationSeverity.Success) { Kept = true });
        first.History.MarkRead(read.Id);
        await first.History.FlushAsync();

        var second = await StartAsync(library);

        Assert.Equal(["Import finished", "Analysis failed"], second.Messages);
        Assert.Equal([false, true], second.History.Entries.Select(entry => entry.IsRead));
        Assert.Equal(1, second.History.UnreadCount);
        var restored = second.History.Entries[1];
        Assert.Equal(
            (read.Id, NotificationSeverity.Error, clock.GetUtcNow() - TimeSpan.FromMinutes(5), new NotificationLibrary(library.Library.Id, library.Layout.RootDirectory)),
            (restored.Id, restored.Severity, restored.At, restored.Library!));
    }

    [Fact]
    public async Task ARestart_KeepsLastingButtons_AndDropsTheOthers()
    {
        var first = await StartAsync();
        first.History.Add(Error("a", new NotificationAction("View failed items", "processing.open") { IsLasting = true }) with
        {
            SecondAction = new NotificationAction("Try again", () => Task.CompletedTask),
        });
        first.History.Add(Error("b", NotificationAction.ShowFile("Show in folder", @"D:\Backups\a.mfcbackup")));
        first.History.Add(Error("c", new NotificationAction("Details", "import.details")));
        first.History.Add(Error("d", new NotificationAction("Undo", () => Task.CompletedTask) { IsLasting = true }));

        Assert.Equal([1, 1, 1, 2], first.History.Entries.OrderByDescending(entry => entry.Message).Select(entry => entry.Actions.Count));
        await first.History.FlushAsync();
        var second = await StartAsync();

        var buttons = second.History.Entries.ToDictionary(entry => entry.Message, entry => entry.Actions);
        Assert.Equal(("View failed items", "processing.open"), Assert.Single(buttons["a"].Select(button => (button.Label, button.CommandId))));
        Assert.Equal(@"D:\Backups\a.mfcbackup", Assert.Single(buttons["b"]).FilePath);
        Assert.Empty(buttons["c"]);
        Assert.Empty(buttons["d"]);
        var text = await File.ReadAllTextAsync(AppFile, Token);
        Assert.DoesNotContain("import.details", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Undo", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EntriesOlderThan30Days_GoAtTheStart_AlsoOfALibraryThatIsNotOpen()
    {
        var closed = LibraryProxy.Open("Closed");
        var first = await StartAsync(closed);
        first.History.Add(Error("library, old"));
        first.History.Add(About("app, old"));
        clock.Advance(TimeSpan.FromMinutes(1));
        first.History.Add(Error("library, 30 days"));
        first.History.Add(About("app, 30 days"));
        await first.History.FlushAsync();

        clock.Advance(NotificationHistory.KeptFor);
        var second = await StartAsync();

        Assert.Equal(["app, 30 days"], second.Messages);
        Assert.Equal(["library, 30 days"], (await StoredAsync(closed.Library.Id)).Select(entry => entry.Message));

        clock.Advance(TimeSpan.FromMinutes(1));
        await StartAsync();
        Assert.False(File.Exists(AppFile));
        Assert.False(File.Exists(FileOf(closed)));
    }

    [Fact]
    public async Task AnOldEntry_GoesWhenOneIsAdded()
    {
        var run = await StartAsync();
        run.History.Add(Error("old"));
        clock.Advance(NotificationHistory.KeptFor + TimeSpan.FromSeconds(1));

        run.History.Add(Error("new"));

        Assert.Equal(["new"], run.Messages);
    }

    [Fact]
    public async Task TheNewest200_AreKept_PerLibraryAndForTheApp()
    {
        var run = await StartAsync(LibraryProxy.Open("Family"));
        for (var number = 1; number <= NotificationHistory.MaxEntries + 5; number++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            run.History.Add(Error($"library {number}"));
            run.History.Add(About($"app {number}"));
        }

        Assert.Equal(2 * NotificationHistory.MaxEntries, run.History.Entries.Count);
        Assert.Equal(["app 205", "library 205"], run.Messages.Take(2).Order());
        Assert.Equal(["app 6", "library 6"], run.Messages.TakeLast(2).Order());
        await run.History.FlushAsync();
        Assert.Equal(NotificationHistory.MaxEntries, (await StoredAsync(null)).Count);
    }

    [Fact]
    public async Task TheSameKey_ReplacesTheOlderEntry_OnTopAndUnread()
    {
        var run = await StartAsync();
        run.History.Add(Error("Backup failed") with { Key = "backup" });
        run.History.Add(Error("Something else"));
        run.History.MarkAllRead();
        clock.Advance(TimeSpan.FromSeconds(1));

        run.History.Add(new Notification("Backup finished", NotificationSeverity.Success, Key: "backup") { Kept = true });

        Assert.Equal(["Backup finished", "Something else"], run.Messages);
        Assert.Equal(1, run.History.UnreadCount);
    }

    [Fact]
    public async Task Withdraw_TakesOnlyTheButtonsThatDoNotLast_AlsoAfterARestart()
    {
        var first = await StartAsync();
        var button = new NotificationAction("Show libraries", "library.switch") { IsLasting = true };
        var passing = new NotificationAction("Try again", "backup.retry");
        first.History.Add(Error("a", button) with { Key = "x", SecondAction = passing });
        first.History.Add(Error("b", passing) with { Key = "y" });

        first.History.Withdraw("x");

        Assert.Equal([("b", 1), ("a", 1)], first.ButtonCounts);
        Assert.Equal("Show libraries", Assert.Single(first.History.Entries[1].Actions).Label);
        await first.History.FlushAsync();
        Assert.Equal([("b", 0), ("a", 1)], (await StartAsync()).ButtonCounts);
    }

    [Fact]
    public async Task ADamagedFile_IsSetAside_AndTheOtherHistoriesStay()
    {
        var library = LibraryProxy.Open("Family");
        var first = await StartAsync(library);
        first.History.Add(Error("library"));
        first.History.Add(About("app"));
        await first.History.FlushAsync();
        await File.WriteAllTextAsync(AppFile, "{ \"version\": 1, \"entries\": [ {", Token);

        var second = await StartAsync(library);

        Assert.Equal(["library"], second.Messages);
        Assert.StartsWith("{ \"version\"", await File.ReadAllTextAsync(AppFile + ".bad", Token), StringComparison.Ordinal);
        second.History.Add(About("app again"));
        await second.History.FlushAsync();
        Assert.Equal(["app again"], (await StoredAsync(null)).Select(entry => entry.Message));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"version\":1,\"entries\":[null]}")]
    [InlineData("{\"version\":1,\"entries\":[{\"id\":\"0197f0a0-0000-7000-8000-000000000001\",\"message\":\"no time\"}]}")]
    public async Task AFileWithMissingValues_IsDamaged(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(AppFile)!);
        await File.WriteAllTextAsync(AppFile, content, Token);

        var run = await StartAsync();

        Assert.Empty(run.History.Entries);
        Assert.Equal(content, await File.ReadAllTextAsync(AppFile + ".bad", Token));
    }

    [Fact]
    public async Task AFileOfANewerVersion_IsLeftAlone_AndNewEntriesStillShow()
    {
        const string Newer = "{\"version\":2,\"entries\":\"another shape\"}";
        Directory.CreateDirectory(Path.GetDirectoryName(AppFile)!);
        await File.WriteAllTextAsync(AppFile, Newer, Token);

        var run = await StartAsync();
        run.History.Add(Error("new"));
        await run.History.FlushAsync();

        Assert.Equal(["new"], run.Messages);
        Assert.Equal(Newer, await File.ReadAllTextAsync(AppFile, Token));
        Assert.False(File.Exists(AppFile + ".bad"));
    }

    [Fact]
    public async Task AFileThatCannotBeReadForNow_LosesNothing_AndIsMergedAtTheNextChange()
    {
        var first = await StartAsync();
        first.History.Add(Error("stored"));
        await first.History.FlushAsync();
        Run second;
        await using (new FileStream(AppFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            second = await StartAsync();
            clock.Advance(TimeSpan.FromSeconds(1));
            second.History.Add(Error("while blocked"));
            await second.History.FlushAsync();
            Assert.Equal(["while blocked"], second.Messages);
        }

        clock.Advance(TimeSpan.FromSeconds(1));
        second.History.Add(Error("after"));
        await second.History.FlushAsync();

        Assert.Equal(["after", "while blocked", "stored"], second.Messages);
        Assert.Equal(second.Messages, (await StoredAsync(null)).Select(entry => entry.Message));
    }

    [Fact]
    public async Task AFileThatCannotBeWritten_StillShowsEverything_AndIsSavedLater()
    {
        var first = await StartAsync();
        first.History.Add(Error("stored"));
        await first.History.FlushAsync();

        // The temporary file's name is taken by a folder, so nothing can be written, as on a full disk.
        Directory.CreateDirectory(AppFile + ".tmp");
        var second = await StartAsync();
        clock.Advance(TimeSpan.FromSeconds(1));
        second.History.Add(Error("new"));
        await second.History.FlushAsync();

        Assert.Equal(["new", "stored"], second.Messages);
        Assert.Equal("stored", Assert.Single(await StoredAsync(null)).Message);

        TemporaryFolder.Delete(AppFile + ".tmp");
        second.History.MarkAllRead();
        await second.History.FlushAsync();
        Assert.Equal([("new", true), ("stored", true)], (await StoredAsync(null)).Select(entry => (entry.Message, entry.IsRead)));
    }

    [Fact]
    public async Task AKeyedEntrySavedLate_LeavesANewerOneOfTheOtherCopy()
    {
        var first = await StartAsync();
        var second = await StartAsync();

        // The first copy can't save for now.
        Directory.CreateDirectory(AppFile + ".tmp");
        first.History.Add(Error("older") with { Key = "x" });
        await first.History.FlushAsync();
        TemporaryFolder.Delete(AppFile + ".tmp");

        clock.Advance(TimeSpan.FromSeconds(1));
        second.History.Add(Error("newer") with { Key = "x" });
        await second.History.FlushAsync();
        first.History.MarkAllRead();
        await first.History.FlushAsync();

        Assert.Equal("newer", Assert.Single(await StoredAsync(null)).Message);
    }

    [Fact]
    public async Task Find_FindsWhatAnotherCopyAddedToALibraryOpenedEarlier()
    {
        var library = LibraryProxy.Open("Family");
        var first = await StartAsync(library);
        first.History.Add(Error("a"));
        await first.History.FlushAsync();
        first.Session.Switch(null);

        // The switch saves in the background; the copies must not wait for each other's lock on a clock that stands still.
        await first.History.FlushAsync();

        var second = await StartAsync(library);
        var id = second.History.Add(Error("b")).Entry!.Id;
        await second.History.FlushAsync();

        Assert.Equal("b", (await first.History.FindAsync(id, Token))?.Message);
    }

    [Fact]
    public async Task TwoRunningCopies_KeepEachOthersChanges()
    {
        var first = await StartAsync();
        first.History.Add(Error("shared"));
        await first.History.FlushAsync();
        var second = await StartAsync();
        var gone = second.History.Entries[0].Id;

        clock.Advance(TimeSpan.FromSeconds(1));
        first.History.Add(Error("from the first"));
        await first.History.FlushAsync();
        clock.Advance(TimeSpan.FromSeconds(1));
        second.History.Remove(gone);
        second.History.Add(Error("from the second"));
        await second.History.FlushAsync();
        await first.History.RefreshAsync();

        Assert.Equal(["from the second", "from the first"], second.Messages);
        Assert.Equal(second.Messages, first.Messages);
    }

    [Fact]
    public async Task TwoRunningCopies_AddingAtOnce_LoseNothing()
    {
#pragma warning disable RS0030 // The code under test waits for the other copy's lock on it.
        var real = TimeProvider.System;
#pragma warning restore RS0030
        var copies = new[] { new Run(folder, real, null), new Run(folder, real, null) };

        await Task.WhenAll(copies.Select((copy, index) => Task.Run(
            async () =>
            {
                for (var number = 0; number < 20; number++)
                {
                    copy.History.Add(Error($"{index}-{number}"));
                    await copy.History.RefreshAsync();
                }
            },
            Token)));

        // On a slow disk a save can give up on the other copy's lock and wait for the next one. One at a time, nothing
        // holds the lock against it; the first is flushed again in case the second still held it.
        foreach (var copy in new[] { copies[0], copies[1], copies[0] })
        {
            await copy.History.FlushAsync();
        }

        Assert.Equal(40, (await StoredAsync(null, real)).Select(entry => entry.Message).Distinct().Count());
    }

    [Fact]
    public async Task SwitchingLibraries_ShowsEachItsOwn_AndTheAppsInBoth()
    {
        var (family, work) = (LibraryProxy.Open("Family"), LibraryProxy.Open("Work"));
        var run = await StartAsync(family);
        run.History.Add(About("app"));
        clock.Advance(TimeSpan.FromSeconds(1));
        run.History.Add(Error("family", new NotificationAction("Try again", () => Task.CompletedTask)));
        run.Session.Switch(work);
        clock.Advance(TimeSpan.FromSeconds(1));
        run.History.Add(Error("work"));

        Assert.Equal(["work", "app"], run.Messages);
        Assert.Equal(2, run.History.UnreadCount);

        // A job of the library that just closed still ends in its own history.
        clock.Advance(TimeSpan.FromSeconds(1));
        run.History.Add(Error("family, late") with { Library = NotificationLibrary.From(family) });
        Assert.Equal(["work", "app"], run.Messages);

        run.Session.Switch(family);
        Assert.Equal([("family, late", 0), ("family", 1), ("app", 0)], run.ButtonCounts);
        run.Session.Switch(null);
        Assert.Equal(["app"], run.Messages);

        await run.History.FlushAsync();
        Assert.Equal(["work", "app"], (await StartAsync(work)).Messages);
    }

    [Fact]
    public async Task Clear_AndUndo_PutsEverythingBackInItsPlace()
    {
        var run = await StartAsync(LibraryProxy.Open("Family"));
        run.History.Add(About("1"));
        clock.Advance(TimeSpan.FromSeconds(1));
        run.History.Add(Error("2", new NotificationAction("Try again", () => Task.CompletedTask)) with { Key = "same" });
        clock.Advance(TimeSpan.FromSeconds(1));
        var last = run.History.Add(Error("3")).Entry!;
        run.History.MarkRead(last.Id);

        var cleared = run.History.Clear();
        Assert.Equal(3, cleared.Count);
        Assert.Empty(run.History.Entries);
        Assert.Equal(0, run.History.UnreadCount);
        clock.Advance(TimeSpan.FromSeconds(1));
        run.History.Add(Error("4"));
        run.History.Restore(cleared);
        run.History.Restore(cleared);

        Assert.Equal([("4", 0), ("3", 0), ("2", 1), ("1", 0)], run.ButtonCounts);
        Assert.Equal(3, run.History.UnreadCount);

        var removed = run.History.Remove(run.History.Entries[2].Id);
        run.History.Add(Error("2 again") with { Key = "same" });
        run.History.Restore(removed);
        Assert.DoesNotContain("2", run.Messages);
        Assert.Equal(0, run.History.Remove(Guid.NewGuid()).Count);
    }

    [Fact]
    public async Task MarkRead_WithTheLibraryOfAClosedOne_ReadsItsEntry()
    {
        var library = LibraryProxy.Open("Family");
        var first = await StartAsync(library);
        var id = first.History.Add(Error("a")).Entry!.Id;
        await first.History.FlushAsync();
        var second = await StartAsync();

        second.History.MarkRead(id, NotificationLibrary.From(library));
        await second.History.FlushAsync();

        var third = await StartAsync();
        Assert.True((await third.History.FindAsync(id, Token))!.IsRead);
    }

    [Fact]
    public async Task Find_AfterARestart_FindsTheEntryOfAClosedLibrary_AndItCanBeReadOnceThatOpens()
    {
        var library = LibraryProxy.Open("Family");
        var first = await StartAsync(library);
        var id = first.History.Add(Error("a", new NotificationAction("View", "x.view") { IsLasting = true })).Entry!.Id;
        await first.History.FlushAsync();

        var second = await StartAsync();
        var found = await second.History.FindAsync(id, Token);

        Assert.Equal(NotificationLibrary.From(library), found!.Library);
        Assert.Equal("x.view", Assert.Single(found.Actions).CommandId);
        Assert.Null(await second.History.FindAsync(Guid.NewGuid(), Token));

        // Right after the switch, before the library's history is loaded.
        second.Session.Switch(library);
        second.History.MarkRead(id);
        await second.History.FlushAsync();
        await TestWait.UntilAsync(() => second.History.Entries is [{ IsRead: true }], () => "the entry isn't read");
    }

    [Fact]
    public async Task ForgetLibrary_DeletesItsFile_AndNoOther()
    {
        var (family, work) = (LibraryProxy.Open("Family"), LibraryProxy.Open("Work"));
        var run = await StartAsync(family);
        run.History.Add(Error("family"));
        run.Session.Switch(work);
        run.History.Add(Error("work"));
        run.History.Add(About("app"));

        await run.History.ForgetLibraryAsync(family.Library.Id);
        await run.History.FlushAsync();

        Assert.False(File.Exists(FileOf(family)));
        Assert.True(File.Exists(FileOf(work)));
        Assert.True(File.Exists(AppFile));
    }

    [Fact]
    public async Task AStoreThatHangs_HoldsUpNeitherAddingNorClosing()
    {
        var store = new HangingStore();
        var history = new NotificationHistory(store, new Session(null), clock, NullLogger<NotificationHistory>.Instance);
        var changes = 0;
        history.Changed += (_, _) => throw new InvalidOperationException("A listener that fails.");
        history.Changed += (_, _) => Interlocked.Increment(ref changes);

        history.Add(Error("a"));
        Assert.Equal("a", Assert.Single(history.Entries).Message);
        Assert.Equal(1, changes);

        var closing = history.FlushAsync();
        Assert.False(closing.IsCompleted);
        clock.Advance(NotificationHistory.FlushTimeout);
        await closing.WaitAsync(TestWait.DefaultTimeout, Token);
    }

    private static Notification Error(string message, NotificationAction? action = null) => new(message, NotificationSeverity.Error, action);

    private static Notification About(string message) => Error(message) with { IsAboutApp = true };

    private string FileOf(IOpenLibrary library) => folder.Combine("notifications", library.Library.Id + ".json");

    private async Task<Run> StartAsync(IOpenLibrary? library = null)
    {
        var run = new Run(folder, clock, library);
        await run.History.StartAsync();
        return run;
    }

    private async Task<IReadOnlyList<StoredNotification>> StoredAsync(Id<Library>? library, TimeProvider? time = null) =>
        (await Run.StoreIn(folder, time ?? clock).UpdateAsync(library, entries => entries, Token)).Entries!;

    /// <summary>One running copy of the app.</summary>
    private sealed class Run
    {
        public Run(TemporaryFolder folder, TimeProvider clock, IOpenLibrary? library)
        {
            Session = new Session(library);
            History = new NotificationHistory(StoreIn(folder, clock), Session, clock, NullLogger<NotificationHistory>.Instance);
        }

        public Session Session { get; }

        public NotificationHistory History { get; }

        public IEnumerable<string> Messages => History.Entries.Select(entry => entry.Message);

        public IEnumerable<(string Message, int Buttons)> ButtonCounts => History.Entries.Select(entry => (entry.Message, entry.Actions.Count));

        public static FileNotificationHistoryStore StoreIn(TemporaryFolder folder, TimeProvider clock) =>
            new(new AppPaths(folder.Path), clock, NullLogger<FileNotificationHistoryStore>.Instance);
    }

    private sealed class Session(IOpenLibrary? library) : ILibrarySession
    {
        public event EventHandler? CurrentChanged;

        public IOpenLibrary? Current { get; private set; } = library;

        public void Switch(IOpenLibrary? library)
        {
            Current = library;
            CurrentChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task SetCurrentAsync(IOpenLibrary? library) => throw new NotSupportedException();
    }

    /// <summary>An open library with only an identity.</summary>
    private class LibraryProxy : DispatchProxy
    {
        private readonly LibraryLayout layout = LibraryLayout.FromDirectory(@"D:\Libraries\Test.mfc");
        private Library? library;

        public static IOpenLibrary Open(string name)
        {
            var open = Create<IOpenLibrary, LibraryProxy>();
            ((LibraryProxy)(object)open).library = Library.Create(name, DateTimeOffset.UnixEpoch);
            return open;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            "get_" + nameof(IOpenLibrary.Library) => library,
            "get_" + nameof(IOpenLibrary.Layout) => layout,
            _ => throw new NotSupportedException(targetMethod?.Name),
        };
    }

    /// <summary>A disk that never answers.</summary>
    private sealed class HangingStore : INotificationHistoryStore
    {
        public Task<StoredNotificationHistory> UpdateAsync(
            Id<Library>? library,
            Func<IReadOnlyList<StoredNotification>, IReadOnlyList<StoredNotification>> change,
            CancellationToken cancellationToken = default) => new TaskCompletionSource<StoredNotificationHistory>().Task;

        public Task<IReadOnlyList<Id<Library>>> ListLibrariesAsync(CancellationToken cancellationToken = default) =>
            new TaskCompletionSource<IReadOnlyList<Id<Library>>>().Task;

        public Task DeleteAsync(Id<Library> library, CancellationToken cancellationToken = default) => new TaskCompletionSource().Task;
    }
}
