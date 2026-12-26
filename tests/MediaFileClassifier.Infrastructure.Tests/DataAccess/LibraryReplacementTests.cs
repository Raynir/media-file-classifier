using System.Globalization;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.DataAccess.Libraries;
using MediaFileClassifier.Testing.Files;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// Swapping a library's files (MFC-365), stopped before and after every single move. The files only have a text that says
/// whose they are, so a swap costs milliseconds and every combination is tried.
/// </summary>
public sealed class LibraryReplacementTests : IDisposable
{
    private const string Restoring = "restoring-0123456789abcdef0123456789abcdef";
    private const string BeforeRestore = "before-restore-20261030-120000-000";
    private const string Replaced = "library-replaced-20261030-120000-000.db";

    // "wanted" is what a stopped swap must end with: the old data, or for a put back, the data that goes back.
    private static readonly Dictionary<string, Case> Cases = new()
    {
        ["restore over a library with a WAL and pictures"] = new(
            Restoring, BeforeRestore, WithPictures: true, Finish: false, Live: ["library.db", "library.db-wal", "covers", "search-images"], Source: ["library.db", "covers"]),
        ["restore that brings more than the library has"] = new(
            Restoring, BeforeRestore, WithPictures: true, Finish: false, Live: ["library.db"], Source: ["library.db", "library.db-wal", "covers", "search-images"]),
        ["undo of a restore"] = new(
            BeforeRestore, "before-restore-20261031-120000-000", WithPictures: true, Finish: false, Live: ["library.db", "covers"], Source: ["library.db", "library.db-wal", "covers"]),
        ["database only"] = new(
            Restoring, Replaced, WithPictures: false, Finish: false, Live: ["library.db", "library.db-wal"], Source: ["library.db"]),
        ["put back after a restore"] = new(
            BeforeRestore, Restoring, WithPictures: true, Finish: true, Live: ["library.db", "library.db-wal", "covers"], Source: ["library.db", "covers", "search-images"]),
        ["put back a database"] = new(
            Replaced, Restoring, WithPictures: false, Finish: true, Live: ["library.db"], Source: ["library.db", "library.db-wal"]),
    };

    private readonly TemporaryFolder temporary = new();
    private int libraries;

    public static TheoryData<string> CaseNames => [.. Cases.Keys];

    // The ones with the most moves, for tests that try every pair of steps.
    public static TheoryData<string> RichCaseNames =>
    [
        "restore over a library with a WAL and pictures",
        "restore that brings more than the library has",
        "put back after a restore",
    ];

    public void Dispose() => temporary.Dispose();

    [Theory]
    [MemberData(nameof(CaseNames))]
    public async Task Swap_PutsTheNewDataInPlace_AndKeepsTheOldWhole(string name)
    {
        var (test, layout) = Create(name);

        await SwapAsync(layout, test);

        AssertPlace(layout, place: null, test.Source, "source");
        AssertPlace(layout, test.Keep, test.Live, "live");
        Assert.False(LibraryReplacement.IsPending(layout));
        Assert.Equal(layout.DatabasePath, LibraryReplacement.FindDatabase(layout));
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public async Task Swap_AStepFails_PutsEverythingBack(string name)
    {
        for (var step = 1; step <= await CountStepsAsync(name); step++)
        {
            var (test, layout) = Create(name);

            await Assert.ThrowsAsync<IOException>(() => SwapAsync(layout, test, StopAt(step, new IOException("The drive is gone."), once: true)));

            AssertBefore(layout, test, $"failed at step {step}");
            Assert.False(LibraryReplacement.IsPending(layout));
        }
    }

    [Theory]
    [MemberData(nameof(RichCaseNames))]
    public async Task Swap_AStepFails_AndSoDoesPuttingBack_TheNextOpenEndsIt(string name)
    {
        for (var step = 1; step <= await CountStepsAsync(name); step++)
        {
            for (var undoStep = step + 1; ; undoStep++)
            {
                var (test, layout) = Create(name);
                var count = 0;
                await Assert.ThrowsAsync<IOException>(() => SwapAsync(layout, test, () =>
                {
                    if (++count == step || count >= undoStep)
                    {
                        throw new IOException("The drive is gone.");
                    }
                }));
                if (count < undoStep)
                {
                    break;
                }

                AssertNothingLost(layout, test, $"step {step}, back {undoStep}");
                await RecoverAsync(layout);
                AssertRecovered(layout, test, $"step {step}, back {undoStep}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public async Task Swap_AppKilledBeforeAStep_TheNextOpenEndsIt(string name)
    {
        for (var step = 1; step <= await CountStepsAsync(name); step++)
        {
            var (test, layout) = Create(name);
            await KillAsync(layout, test, step);

            AssertNothingLost(layout, test, $"killed at step {step}");
            await RecoverAsync(layout);
            AssertRecovered(layout, test, $"killed at step {step}");

            // Nothing is left to do, however often the library is opened.
            await RecoverAsync(layout);
            AssertRecovered(layout, test, $"killed at step {step}, opened twice");
        }
    }

    [Theory]
    [MemberData(nameof(RichCaseNames))]
    public async Task Recovery_KilledToo_TheOneAfterItEndsIt(string name)
    {
        for (var step = 1; step <= await CountStepsAsync(name); step++)
        {
            for (var second = 1; ; second++)
            {
                var (test, layout) = Create(name);
                await KillAsync(layout, test, step);
                try
                {
                    await RecoverAsync(layout, StopAt(second, new KilledException()));
                    break;
                }
                catch (KilledException)
                {
                    AssertNothingLost(layout, test, $"killed at step {step}, then {second}");
                }

                await RecoverAsync(layout);
                AssertRecovered(layout, test, $"killed at step {step}, then {second}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(RichCaseNames))]
    public async Task Recovery_AStepFails_ReportsNotWritable_AndTheNextOneEndsIt(string name)
    {
        for (var step = 1; step <= await CountStepsAsync(name); step++)
        {
            for (var second = 1; ; second++)
            {
                var (test, layout) = Create(name);
                await KillAsync(layout, test, step);
                var stop = StopAt(second, new IOException("The drive is gone."));
                try
                {
                    await RecoverAsync(layout, stop);
                    break;
                }
                catch (LibraryOpenException exception)
                {
                    Assert.Equal(LibraryOpenError.NotWritable, exception.Error);
                    AssertNothingLost(layout, test, $"killed at step {step}, failed at {second}");
                }

                await RecoverAsync(layout);
                AssertRecovered(layout, test, $"killed at step {step}, failed at {second}");
            }
        }
    }

    [Theory]
    [InlineData(FileShare.Read)]
    [InlineData(FileShare.None)]
    public async Task Swap_TheJournalCantBeDeleted_TheOldDataIsInPlace_AndOpensOnceTheJournalIsFree(FileShare share)
    {
        var (test, layout) = Create("restore over a library with a WAL and pictures");
        FileStream? held = null;
        try
        {
            await Assert.ThrowsAsync<IOException>(() => SwapAsync(layout, test, () => held ??= HoldJournal(layout, share)));

            AssertBefore(layout, test, "journal held");
            Assert.True(LibraryReplacement.IsPending(layout));
            Assert.Equal(layout.DatabasePath, LibraryReplacement.FindDatabase(layout));
            var error = await Assert.ThrowsAsync<LibraryOpenException>(() => RecoverAsync(layout));
            Assert.Equal(LibraryOpenError.NotWritable, error.Error);

            // Another swap would write over the only note of where the files are.
            await Assert.ThrowsAsync<IOException>(() => SwapAsync(layout, test));
            AssertBefore(layout, test, "second swap");
        }
        finally
        {
            held?.Dispose();
        }

        await RecoverAsync(layout);
        AssertRecovered(layout, test, "journal free");
    }

    // MFC-365: killed before its first move, or between the database's two moves.
    [Theory]
    [InlineData("put back after a restore", 1)]
    [InlineData("put back after a restore", 2)]
    [InlineData("put back a database", 1)]
    [InlineData("put back a database", 2)]
    public async Task Recovery_TheDatabaseToPutBackIsGone_LeavesTheOneInPlace(string name, int killedAt)
    {
        var (test, layout) = Create(name);
        await KillAsync(layout, test, killedAt);
        File.Delete(PartPath(layout, test.From, "library.db"));
        Assert.Equal("live", File.ReadAllText(LibraryReplacement.FindDatabase(layout)));

        await RecoverAsync(layout);

        AssertPlace(layout, place: null, test.Live, "live");
        AssertPlace(layout, test.Keep, [], "live");
        Assert.False(LibraryReplacement.IsPending(layout));
        Assert.Equal(layout.DatabasePath, LibraryReplacement.FindDatabase(layout));
    }

    [Fact]
    public async Task Recovery_PutBackAlready_AndTheReplacedDatabaseIsGone_KeepsTheWal()
    {
        var (test, layout) = Create("put back a database");
        await KillAsync(layout, test, await CountStepsAsync("put back a database"));
        File.Delete(PartPath(layout, test.Keep, "library.db"));

        await RecoverAsync(layout);

        AssertPlace(layout, place: null, test.Source, "source");
        Assert.False(LibraryReplacement.IsPending(layout));
    }

    [Fact]
    public async Task Recovery_NoDatabaseIsLeft_IsReportedEveryTime()
    {
        var (test, layout) = Create("put back a database");
        await KillAsync(layout, test, 1);
        File.Delete(PartPath(layout, test.From, "library.db"));
        File.Delete(layout.DatabasePath);

        await Assert.ThrowsAsync<LibraryOpenException>(() => RecoverAsync(layout));
        await Assert.ThrowsAsync<LibraryOpenException>(() => RecoverAsync(layout));
    }

    [Fact]
    public async Task Swap_TheNewDatabaseDisappears_PutsTheOldBack()
    {
        var (test, layout) = Create("database only");

        await Assert.ThrowsAsync<FileNotFoundException>(() => SwapAsync(layout, test, () => File.Delete(Path.Combine(layout.BackupsDirectory, Restoring, "library.db"))));

        AssertPlace(layout, place: null, test.Live, "live");
        Assert.False(LibraryReplacement.IsPending(layout));
    }

    [Fact]
    public async Task Swap_AFileInUse_PutsEverythingBack()
    {
        var (test, layout) = Create("restore over a library with a WAL and pictures");
        await using (new FileStream(Path.Combine(layout.CoversDirectory, "a.webp"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var exception = await Record.ExceptionAsync(() => SwapAsync(layout, test));
            Assert.True(exception is IOException or UnauthorizedAccessException, exception?.ToString());
        }

        AssertBefore(layout, test, "cover in use");
        Assert.False(LibraryReplacement.IsPending(layout));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ \"Version\": 1, \"Sour")]
    [InlineData("null")]
    [InlineData("""{"Version":1,"Source":"..\\..\\elsewhere","Keep":"before-restore-20261030-120000-000","FinishAfterCrash":true,"Parts":[{"Name":"library.db","HadLive":true,"HasSource":true}]}""")]
    [InlineData("""{"Version":1,"Source":"restoring-0123456789abcdef0123456789abcdef","Keep":"before-restore-20261030-120000-000","FinishAfterCrash":true,"Parts":[{"Name":"..\\x","HadLive":true,"HasSource":true}]}""")]
    public async Task Recovery_AJournalThatIsntOne_ChangesNothing_AndIsRemoved(string journal)
    {
        var (test, layout) = Create("restore over a library with a WAL and pictures");
        await File.WriteAllTextAsync(JournalPath(layout), journal, TestContext.Current.CancellationToken);

        await RecoverAsync(layout);

        AssertBefore(layout, test, "unreadable journal");
        Assert.False(LibraryReplacement.IsPending(layout));
    }

    [Fact]
    public async Task Recovery_AnUnreadableJournalAndNoDatabase_LeavesAllForTheUser()
    {
        var (_, layout) = Create("database only");
        await File.WriteAllTextAsync(JournalPath(layout), "?", TestContext.Current.CancellationToken);
        File.Delete(layout.DatabasePath);

        await Assert.ThrowsAsync<LibraryOpenException>(() => RecoverAsync(layout));

        Assert.True(LibraryReplacement.IsPending(layout));
        Assert.True(Directory.Exists(Path.Combine(layout.BackupsDirectory, Restoring)));
    }

    [Fact]
    public async Task Swap_WithoutADatabaseOrOverKeptData_IsRefusedBeforeAnythingMoves()
    {
        var (test, layout) = Create("database only");
        await File.WriteAllTextAsync(Path.Combine(layout.BackupsDirectory, Replaced), "kept earlier", TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<IOException>(() => SwapAsync(layout, test));
        Assert.Equal("kept earlier", await File.ReadAllTextAsync(Path.Combine(layout.BackupsDirectory, Replaced), TestContext.Current.CancellationToken));
        Assert.False(LibraryReplacement.IsPending(layout));
        File.Delete(Path.Combine(layout.BackupsDirectory, Replaced));

        File.Delete(Path.Combine(layout.BackupsDirectory, Restoring, "library.db"));
        await Assert.ThrowsAsync<FileNotFoundException>(() => SwapAsync(layout, test));
        AssertPlace(layout, place: null, test.Live, "live");
        Assert.False(LibraryReplacement.IsPending(layout));
    }

    private static string JournalPath(LibraryLayout layout) => Path.Combine(layout.BackupsDirectory, LibraryReplacement.JournalFileName);

    private static FileStream HoldJournal(LibraryLayout layout, FileShare share) => new(JournalPath(layout), FileMode.Open, FileAccess.Read, share);

    private static Task SwapAsync(LibraryLayout layout, Case test, Action? beforeStep = null) =>
        new LibraryReplacement(layout, NullLogger.Instance) { BeforeStep = beforeStep }.SwapAsync(test.From, test.Keep, test.WithPictures, test.Finish);

    private static Task RecoverAsync(LibraryLayout layout, Action? beforeStep = null) =>
        new LibraryReplacement(layout, NullLogger.Instance) { BeforeStep = beforeStep }.RecoverAsync();

    // The exception isn't one the swap handles, so the journal and the files stay as they are at that moment.
    private static async Task KillAsync(LibraryLayout layout, Case test, int step)
    {
        await Assert.ThrowsAsync<KilledException>(() => SwapAsync(layout, test, StopAt(step, new KilledException())));
        Assert.True(LibraryReplacement.IsPending(layout));
    }

    private static Action StopAt(int step, Exception exception, bool once = false)
    {
        var count = 0;
        return () =>
        {
            count++;
            if (count == step || (!once && count > step))
            {
                throw exception;
            }
        };
    }

    private static void AssertBefore(LibraryLayout layout, Case test, string when)
    {
        AssertPlace(layout, place: null, test.Live, "live", when);
        AssertPlace(layout, test.From, test.Source, "source", when);
        AssertPlace(layout, test.Keep, [], "live", when);
    }

    private static void AssertRecovered(LibraryLayout layout, Case test, string when)
    {
        Assert.False(LibraryReplacement.IsPending(layout), when);
        if (test.Finish)
        {
            AssertPlace(layout, place: null, test.Source, "source", when);
            AssertPlace(layout, test.Keep, test.Live, "live", when);
        }
        else
        {
            AssertBefore(layout, test, when);
        }
    }

    // Every file is still somewhere, and the app can name the database that the next open puts in place.
    private static void AssertNothingLost(LibraryLayout layout, Case test, string when)
    {
        foreach (var (parts, owner, place) in new[] { (test.Live, "live", test.Keep), (test.Source, "source", test.From) })
        {
            foreach (var part in parts)
            {
                Assert.True(
                    ReadPart(layout, null, part) == owner || ReadPart(layout, place, part) == owner,
                    $"{when}: {part} of {owner} is gone");
            }
        }

        Assert.Equal(test.Finish ? "source" : "live", File.ReadAllText(LibraryReplacement.FindDatabase(layout)));
    }

    private static void AssertPlace(LibraryLayout layout, string? place, string[] parts, string owner, string? when = null)
    {
        foreach (var part in new[] { "library.db", "library.db-wal", "covers", "search-images" })
        {
            Assert.True(
                ReadPart(layout, place, part) == (parts.Contains(part) ? owner : null),
                $"{when}: {part} in {place ?? "the library"} is {ReadPart(layout, place, part) ?? "missing"}");
        }
    }

    private static string? ReadPart(LibraryLayout layout, string? place, string part)
    {
        var path = PartPath(layout, place, part);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private static string PartPath(LibraryLayout layout, string? place, string part)
    {
        var path = place is null ? Path.Combine(layout.RootDirectory, part)
            : place.EndsWith(".db", StringComparison.Ordinal) ? Path.Combine(layout.BackupsDirectory, part.Replace("library.db", place, StringComparison.Ordinal))
            : Path.Combine(layout.BackupsDirectory, place, part);
        return part.StartsWith("library.db", StringComparison.Ordinal) ? path : Path.Combine(path, "a.webp");
    }

    private async Task<int> CountStepsAsync(string name)
    {
        var (test, layout) = Create(name);
        var steps = 0;
        await SwapAsync(layout, test, () => steps++);
        Assert.True(steps >= 3, "At least two moves and the journal's deletion.");
        return steps;
    }

    private (Case Test, LibraryLayout Layout) Create(string name)
    {
        var test = Cases[name];
        var layout = LibraryLayout.FromDirectory(temporary.Combine((++libraries).ToString(CultureInfo.InvariantCulture) + ".mfc"));
        foreach (var (parts, owner, place) in new[] { (test.Live, "live", null), (test.Source, "source", (string?)test.From) })
        {
            foreach (var part in parts)
            {
                var path = PartPath(layout, place, part);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, owner);
            }
        }

        File.WriteAllText(layout.DatabasePath + "-shm", "a cache");
        return (test, layout);
    }

    private sealed record Case(string From, string Keep, bool WithPictures, bool Finish, string[] Live, string[] Source);

    private sealed class KilledException : Exception;
}
