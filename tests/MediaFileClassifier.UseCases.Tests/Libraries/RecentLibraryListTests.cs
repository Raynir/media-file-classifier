using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.UseCases.Libraries.RecentLibraryList;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.UseCases.Tests.Libraries;

/// <summary>
/// Tests for the recent list behind the library switcher (E02-S08-T02): Undo, Find folder and the background check.
/// </summary>
public sealed class RecentLibraryListTests
{
    private const string A = @"D:\A.mfc";
    private const string B = @"D:\B.mfc";
    private const string C = @"D:\C.mfc";
    private const string Moved = @"E:\Moved\B.mfc";

    private readonly FakeSettingsService settings = new();
    private readonly FakeLibraryStore store = new();
    private readonly LibraryIdentity identityB = new(Id<Library>.New(), "B");

    public RecentLibraryListTests() =>
        settings.Save(new AppSettings
        {
            LastLibraryPath = B,
            RecentLibraries =
            [
                Entry(A, "A", 3),
                Entry(B, "B", 2) with { LibraryId = identityB.Id.Value },
                Entry(C, "C", 1),
            ],
        });

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IEnumerable<string> Paths => settings.Current.RecentLibraries!.Select(entry => entry.Path);

    [Fact]
    public async Task Remove_ThenPutBack_RestoresTheRowInItsPlace_AndTheLastLibrary()
    {
        var before = settings.Current;
        var removed = await Handlers().Handle(new RemoveRecentLibraryCommand(B), Token);
        Assert.Equal([A, C], Paths);
        Assert.Null(settings.Current.LastLibraryPath);

        await Handlers().Handle(new RestoreRecentLibraryCommand(removed!), Token);

        Assert.Equal(before.RecentLibraries, settings.Current.RecentLibraries);
        Assert.Equal(B, settings.Current.LastLibraryPath);
    }

    [Fact]
    public async Task PutBack_WhenItWasOpenedAgainMeanwhile_KeepsTheNewRow()
    {
        var removed = await Handlers().Handle(new RemoveRecentLibraryCommand(B), Token);
        var opened = Entry(@"d:\b.mfc", "B", 9);
        settings.Update(current => current with { LastLibraryPath = opened.Path, RecentLibraries = [opened, .. current.RecentLibraries!] });

        await Handlers().Handle(new RestoreRecentLibraryCommand(removed!), Token);

        Assert.Equal([opened.Path, A, C], Paths);
        Assert.Equal(opened.Path, settings.Current.LastLibraryPath);
    }

    [Fact]
    public async Task Remove_UnknownLibrary_RemovesNothing()
    {
        Assert.Null(await Handlers().Handle(new RemoveRecentLibraryCommand(@"D:\X.mfc"), Token));
        Assert.Equal([A, B, C], Paths);
    }

    [Fact]
    public async Task ChangePath_ToTheSameLibrary_ChangesTheRowInItsPlace()
    {
        store.Identities[Moved] = identityB with { Name = "B renamed" };

        var result = await ChangeAsync(B);

        Assert.Equal(ChangeRecentLibraryPathOutcome.Changed, result.Outcome);
        Assert.Equal([A, Moved, C], Paths);
        Assert.Equal("B renamed", settings.Current.RecentLibraries![1].Name);
        Assert.Equal(Moved, settings.Current.LastLibraryPath);
        Assert.Empty(store.Opened);
    }

    [Fact]
    public async Task ChangePath_ToAFolderThatHasARowAlready_LeavesOneRow()
    {
        store.Identities[Moved] = identityB;
        settings.Update(current => current with { RecentLibraries = [Entry(Moved, "B", 5), .. current.RecentLibraries!] });

        await ChangeAsync(B);

        Assert.Equal([A, Moved, C], Paths);
    }

    [Fact]
    public async Task ChangePath_ToAnotherLibrary_IsRefusedWithItsName()
    {
        store.Identities[Moved] = new LibraryIdentity(Id<Library>.New(), "B");

        var result = await ChangeAsync(B);

        Assert.Equal(new ChangeRecentLibraryPathResult(ChangeRecentLibraryPathOutcome.OtherLibrary, "B"), result);
        Assert.Equal([A, B, C], Paths);
    }

    [Theory]
    [InlineData("a", ChangeRecentLibraryPathOutcome.Changed)]
    [InlineData("Other", ChangeRecentLibraryPathOutcome.OtherLibrary)]
    public async Task ChangePath_OfARowWithoutAnId_GoesByTheName(string found, ChangeRecentLibraryPathOutcome expected)
    {
        store.Identities[Moved] = new LibraryIdentity(Id<Library>.New(), found);

        Assert.Equal(expected, (await ChangeAsync(A)).Outcome);
        Assert.Equal(expected == ChangeRecentLibraryPathOutcome.Changed, settings.Current.RecentLibraries![0].LibraryId is not null);
    }

    [Theory]
    [InlineData(B, ChangeRecentLibraryPathOutcome.NotALibrary)]
    [InlineData(@"D:\X.mfc", ChangeRecentLibraryPathOutcome.NotInList)]
    public async Task ChangePath_WithNothingToChange_SaysWhy(string row, ChangeRecentLibraryPathOutcome expected)
    {
        Assert.Equal(expected, (await ChangeAsync(row)).Outcome);
        Assert.Equal([A, B, C], Paths);
    }

    [Fact]
    public async Task Check_ASlowDrive_HoldsUpOnlyItsOwnRow_AndCanBeCancelled()
    {
        using var release = new ManualResetEventSlim();
        var handlers = Handlers(path => path != B || release.Wait(TimeSpan.FromMinutes(1)));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var slow = handlers.Handle(new CheckRecentLibraryCommand(B), cancel.Token);
        var rows = await handlers.Handle(new ListRecentLibrariesQuery(), Token);
        var fast = await handlers.Handle(new CheckRecentLibraryCommand(A), Token);

        Assert.Equal(3, rows.Count);
        Assert.True(fast);
        Assert.False(slow.IsCompleted);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => slow);
        release.Set();
    }

    [Fact]
    public async Task Check_AnAvailableRowWithoutAnId_GivesItOne()
    {
        store.Identities[A] = new LibraryIdentity(Id<Library>.New(), "A");

        Assert.True(await Handlers().Handle(new CheckRecentLibraryCommand(A), Token));
        Assert.True(await Handlers().Handle(new CheckRecentLibraryCommand(C), Token));
        Assert.False(await Handlers(_ => false).Handle(new CheckRecentLibraryCommand(B), Token));

        Assert.Equal([store.Identities[A].Id.Value, identityB.Id.Value, null], settings.Current.RecentLibraries!.Select(entry => entry.LibraryId));
    }

    private static RecentLibrary Entry(string path, string name, int day) => new(path, name, DateTimeOffset.UnixEpoch.AddDays(day));

    private Task<ChangeRecentLibraryPathResult> ChangeAsync(string row) =>
        new ChangeRecentLibraryPathCommandHandler(settings, store, NullLogger<ChangeRecentLibraryPathCommandHandler>.Instance)
            .Handle(new ChangeRecentLibraryPathCommand(row, Moved), Token);

    private RecentLibraryHandlers Handlers(Func<string, bool>? isAvailable = null) =>
        new(settings, new Locations(isAvailable ?? (_ => true)), store, NullLogger<RecentLibraryHandlers>.Instance);

    private sealed class Locations(Func<string, bool> isAvailable) : ILibraryLocations
    {
        public string DefaultParentDirectory => @"D:\";

        public LibraryLocationInfo Inspect(string parentDirectory, string libraryName) => throw new NotSupportedException();

        public bool IsAvailable(string libraryDirectory) => isAvailable(libraryDirectory);
    }
}
