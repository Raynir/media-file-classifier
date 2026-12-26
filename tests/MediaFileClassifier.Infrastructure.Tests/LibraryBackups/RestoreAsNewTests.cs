using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.DataAccess.Libraries;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.LibraryPackages;
using MediaFileClassifier.UseCases.Libraries;
using MediaFileClassifier.UseCases.Libraries.OpenLibrary;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;
using static MediaFileClassifier.Infrastructure.Tests.LibraryBackups.RestoreTestFiles;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryBackups;

/// <summary>
/// Restoring a backup as a new library (MFC-365) on real library files: it opens, or nothing of it is left and the open
/// library stays open.
/// </summary>
[Collection(PackageResolveLockCollection.Name)]
public sealed class RestoreAsNewTests : IAsyncLifetime
{
    private RestoreTestBed bed = null!;
    private IOpenLibrary? open;
    private string backup = null!;
    private string copy = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Parent => bed.Temporary.Combine("new", "libraries");

    private string Target => Path.Combine(Parent, "Work.mfc");

    public async ValueTask InitializeAsync()
    {
        bed = await RestoreTestBed.CreateAsync();
        open = bed.Session.Current;
        (backup, copy) = await bed.BackUpArchiveAsync();
    }

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task RestoreAsNew_OpensTheLibraryUnderItsNewName_AndItRestoresLikeAnyOther()
    {
        var steps = new List<RestoreLibraryStage>();

        var restored = await RestoreAsync(backup, step => steps.Add(step.Stage), name: " Work ");

        Assert.True(restored.Succeeded);
        Assert.Equal(Target, restored.LibraryDirectory);
        Assert.Equal(bed.Layout.RootDirectory, restored.Left!.LibraryDirectory);
        Assert.Equal([RestoreLibraryStage.Unpacking, RestoreLibraryStage.Opening], steps.Distinct());
        var library = bed.Session.Current!;
        Assert.Equal("Work", library.Library.Name);
        Assert.Equal("2 items, cover cccc", await bed.DescribeOpenAsync());
        Assert.Equal(["Work.mfc"], Entries(Parent));
        Assert.Equal((Target, library.Library.Id.Value), (bed.Settings.Current.RecentLibraries![0].Path, bed.Settings.Current.RecentLibraries[0].LibraryId));

        // The round trip: the backup is of this library now, and restores in place.
        await library.Items.DeleteAsync((await library.Items.GetPageAsync(0, 1, Token))[0].Id, Token);
        Assert.True((await bed.SendAsync(new CheckLibraryBackupQuery(backup), Token)).IsOpenLibrary);
        Assert.True((await bed.RestoreAsync(backup)).Succeeded);
        Assert.Equal("2 items, cover cccc", await bed.DescribeOpenAsync());
    }

    [Fact]
    public async Task RestoreAsNew_ACopyOfAnOlderSchema_UpdatesIt()
    {
        await DowngradeAsync(copy);

        Assert.True((await bed.SendAsync(new CheckLibraryBackupQuery(copy), Token)).NeedsUpdate);
        var restored = await RestoreAsync(copy);

        Assert.True(restored.Succeeded);
        Assert.Equal(Library.CurrentSchemaVersion, bed.Session.Current!.Library.SchemaVersion);
        Assert.Equal("2 items, cover ", await bed.DescribeOpenAsync());
    }

    [Fact]
    public async Task RestoreAsNew_NoLibraryOpen_AndAnEmptyFolderInPlace_Works()
    {
        await bed.Session.SetCurrentAsync(null);
        Directory.CreateDirectory(Target);

        var restored = await RestoreAsync(backup);

        Assert.True(restored.Succeeded);
        Assert.Null(restored.Left);
        Assert.Equal("2 items, cover cccc", await bed.DescribeOpenAsync());
    }

    [Theory]
    [InlineData("missing", RestoreLibraryAsNewFailure.BackupMissing)]
    [InlineData("text", RestoreLibraryAsNewFailure.NotABackup)]
    [InlineData("package", RestoreLibraryAsNewFailure.MetadataPackage)]
    [InlineData("damaged mfcbackup", RestoreLibraryAsNewFailure.BackupDamaged)]
    [InlineData("newer db", RestoreLibraryAsNewFailure.NewerVersion)]
    [InlineData("in use", RestoreLibraryAsNewFailure.BackupNotReadable)]
    public async Task RestoreAsNew_AFileThatCantBeRestored_SaysWhy_AndLeavesNothing(string kind, RestoreLibraryAsNewFailure expected)
    {
        var path = await MakeAsync(bed, kind, backup);
        await using var held = kind == "in use" ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None) : null;

        Assert.Equal(expected, (await RestoreAsync(path)).Failure);
        AssertNothingLeft();
    }

    [Theory]
    [InlineData("", LibraryLocationError.NameMissing)]
    [InlineData("a?", LibraryLocationError.NameInvalid)]
    [InlineData("Taken", LibraryLocationError.AlreadyExists)]
    public async Task RestoreAsNew_ANameThatCantBeUsed_IsRefused(string name, LibraryLocationError expected)
    {
        var taken = Path.Combine(Parent, "Taken.mfc");
        Directory.CreateDirectory(taken);
        await File.WriteAllTextAsync(Path.Combine(taken, "notes.txt"), "mine", Token);

        var result = await RestoreAsync(backup, name: name);

        Assert.Equal((RestoreLibraryAsNewFailure.Location, expected), (result.Failure, result.LocationError));
        Assert.Equal(["Taken.mfc"], Entries(Parent));
        Assert.Equal(["notes.txt"], Entries(taken));
        Assert.Same(open, bed.Session.Current);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RestoreAsNew_SomethingAppearsInItsPlaceWhileUnpacking_StaysAsItIs(bool isFolder)
    {
        var result = await RestoreAsync(backup, step =>
        {
            if (step.Fraction is > 0)
            {
                if (isFolder)
                {
                    Directory.CreateDirectory(Target);
                }

                File.WriteAllText(isFolder ? Path.Combine(Target, "notes.txt") : Target, "mine");
            }
        });

        Assert.Equal((RestoreLibraryAsNewFailure.Location, LibraryLocationError.AlreadyExists), (result.Failure, result.LocationError));
        Assert.Equal(["Work.mfc"], Entries(Parent));
        Assert.Equal("mine", await File.ReadAllTextAsync(isFolder ? Path.Combine(Target, "notes.txt") : Target, Token));
        Assert.Same(open, bed.Session.Current);
    }

    [Theory]
    [InlineData("recent")]
    [InlineData("recent without ID")]
    [InlineData("open")]
    [InlineData("gone")]
    public async Task RestoreAsNew_ALibraryThatIsOnThisComputer_IsNamedInstead(string known)
    {
        var archive = Path.Combine(bed.Temporary.Combine("elsewhere"), "Archive.mfc");
        var id = (await bed.Files.IdentifyAsync(backup, Token)).LibraryId!.Value.Value;
        bed.Settings.Current = new AppSettings
        {
            RecentLibraries =
            [
                new RecentLibrary(bed.Layout.RootDirectory, "test", LibraryTestBed.Start),
                new RecentLibrary(archive, "Archive", LibraryTestBed.Start) { LibraryId = known == "recent without ID" ? null : id },
            ],
        };
        if (known == "open")
        {
            Assert.True((await bed.SendAsync(new OpenLibraryCommand(archive), Token)).Succeeded);
            open = bed.Session.Current;
        }
        else if (known == "gone")
        {
            Directory.Move(archive, archive + ".away");
        }

        var check = await bed.SendAsync(new CheckLibraryBackupQuery(backup), Token);
        var result = await RestoreAsync(backup);

        Assert.Equal(known == "open", check.IsOpenLibrary);
        Assert.Equal(known is "open" or "gone" ? null : archive, check.ExistingLibraryDirectory);
        if (known == "gone")
        {
            Assert.True(result.Succeeded);
            return;
        }

        Assert.Equal((RestoreLibraryAsNewFailure.AlreadyOnThisComputer, archive), (result.Failure, result.LibraryDirectory));
        AssertNothingLeft();
    }

    [Fact]
    public async Task RestoreAsNew_AKnownLibraryThatDoesntOpen_CanBeRestoredNextToIt()
    {
        var archive = Path.Combine(bed.Temporary.Combine("elsewhere"), "Archive.mfc");
        bed.Settings.Current = new AppSettings { RecentLibraries = [new RecentLibrary(archive, "Archive", LibraryTestBed.Start)] };
        Assert.Equal(RestoreLibraryAsNewFailure.AlreadyOnThisComputer, (await RestoreAsync(backup)).Failure);

        Assert.True((await bed.SendAsync(new RestoreLibraryAsNewCommand(backup, Parent, "Work") { AllowSecondCopy = true }, Token)).Succeeded);

        Assert.True(File.Exists(Path.Combine(archive, "library.db")));
        Assert.Equal("2 items, cover cccc", await bed.DescribeOpenAsync());

        // Never of the open one, which can be restored in place.
        var again = await bed.SendAsync(new RestoreLibraryAsNewCommand(backup, Parent, "Again") { AllowSecondCopy = true }, Token);
        Assert.Equal((RestoreLibraryAsNewFailure.AlreadyOnThisComputer, Target), (again.Failure, again.LibraryDirectory));
        Assert.Equal(["Work.mfc"], Entries(Parent));
    }

    [Fact]
    public async Task RestoreAsNew_TheLibraryIsOpenedWhileUnpacking_MakesNoSecondOne()
    {
        var archive = Path.Combine(bed.Temporary.Combine("elsewhere"), "Archive.mfc");
        using var opened = new ManualResetEventSlim();

        var result = await RestoreAsync(backup, step =>
        {
            if (step.Fraction is > 0 && !opened.IsSet)
            {
                Task.Run(() => bed.SendAsync(new OpenLibraryCommand(archive), Token), Token).GetAwaiter().GetResult();
                opened.Set();
            }
        });

        Assert.Equal((RestoreLibraryAsNewFailure.AlreadyOnThisComputer, archive), (result.Failure, result.LibraryDirectory));
        open = bed.Session.Current;
        Assert.Equal(archive, open!.Layout.RootDirectory);
        AssertNothingLeft();
    }

    [Fact]
    public async Task RestoreAsNew_TwiceAtOnce_MakesOneLibrary()
    {
        var results = await Task.WhenAll(RestoreAsync(backup), RestoreAsync(backup, name: "Second"));

        Assert.Single(results, result => result.Succeeded);
        Assert.Single(results, result => result.Failure == RestoreLibraryAsNewFailure.AlreadyOnThisComputer);
        Assert.Single(Entries(Parent));
    }

    [Fact]
    public async Task RestoreAsNew_TooLittleRoom_SaysHowMuchIsMissing()
    {
        var required = (await bed.SendAsync(new CheckLibraryBackupQuery(backup), Token)).RequiredBytes;
        bed.Files.FreeSpace = _ => required - 100;

        var result = await RestoreAsync(backup);

        Assert.Equal((RestoreLibraryAsNewFailure.NoSpace, 100L), (result.Failure, result.MissingBytes));
        AssertNothingLeft();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoreAsNew_TheDiskFillsUpWhileUnpacking_LeavesOnlyWhatWasThere(bool folderExisted)
    {
        if (folderExisted)
        {
            Directory.CreateDirectory(Target);
        }

        var result = await RestoreAsync(folderExisted ? copy : backup, step =>
        {
            if (step.Fraction is > 0)
            {
                throw new IOException("There is not enough space on the disk.", unchecked((int)0x80070070));
            }
        });

        Assert.Equal(RestoreLibraryAsNewFailure.NoSpace, result.Failure);
        AssertNothingLeft(folderExisted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoreAsNew_CancelledWhileUnpacking_LeavesNothing(bool atTheEnd)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RestoreAsync(
            backup,
            step =>
            {
                if (step.Stage == RestoreLibraryStage.Unpacking && (!atTheEnd || step.Fraction > 0.5))
                {
                    cancel.Cancel();
                }
            },
            cancellationToken: cancel.Token));

        AssertNothingLeft();
    }

    [Fact]
    public async Task RestoreAsNew_CancelledAfterUnpacking_BeforeOpening_LeavesNothing()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RestoreAsync(
            backup,
            step =>
            {
                if (step.Stage == RestoreLibraryStage.Opening)
                {
                    cancel.Cancel();
                }
            },
            cancellationToken: cancel.Token));

        AssertNothingLeft();
    }

    [Fact]
    public async Task RestoreAsNew_CancelledWhileOpening_OpensIt()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        bed.BeforeOpen = cancel.CancelAsync;

        Assert.True((await RestoreAsync(backup, cancellationToken: cancel.Token)).Succeeded);
        Assert.Equal(Target, bed.Session.Current!.Layout.RootDirectory);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoreAsNew_ItDoesntOpen_DeletesOnlyTheNewLibrary(bool folderExisted)
    {
        if (folderExisted)
        {
            Directory.CreateDirectory(Target);
        }

        bed.BeforeOpen = () => throw new IOException("It doesn't open.");

        var result = await RestoreAsync(backup);

        Assert.Equal((RestoreLibraryAsNewFailure.OpenFailed, null), (result.Failure, result.LibraryDirectory));
        AssertNothingLeft(folderExisted);
    }

    [Fact]
    public async Task RestoreAsNew_ItsUpdateFails_DeletesItWithTheCopyTheUpdateMade()
    {
        // Says that the last two updates are missing; the first of them makes a table that is there already.
        await ExecuteAsync(copy, "DELETE FROM schema_version WHERE MigrationId IN (SELECT MigrationId FROM schema_version ORDER BY MigrationId DESC LIMIT 2)");

        var result = await RestoreAsync(copy);

        Assert.Equal(RestoreLibraryAsNewFailure.OpenFailed, result.Failure);
        Assert.Equal(LibraryOpenError.MigrationFailed, result.OpenError);
        Assert.Null(result.LibraryDirectory);
        AssertNothingLeft();
    }

    [Fact]
    public async Task RestoreAsNew_AnotherAppHasItOpen_StaysAndIsNamed()
    {
        LibraryLock? held = null;
        bed.BeforeOpen = () =>
        {
            held = LibraryLock.Acquire(LibraryLayout.FromDirectory(Target), LibraryTestBed.Start);
            return Task.CompletedTask;
        };

        var result = await RestoreAsync(backup);

        held!.Dispose();
        Assert.Equal((RestoreLibraryAsNewFailure.OpenFailed, LibraryOpenError.InUse, Target), (result.Failure, result.OpenError, result.LibraryDirectory));
        Assert.Same(open, bed.Session.Current);
        bed.BeforeOpen = () => Task.CompletedTask;
        Assert.True((await bed.SendAsync(new OpenLibraryCommand(Target), Token)).Succeeded);
        Assert.Equal("2 items, cover cccc", await bed.DescribeOpenAsync());
    }

    // What a kill leaves while unpacking: a folder with a name of its own, which the next restore there deletes.
    [Fact]
    public async Task RestoreAsNew_AfterAKillWhileUnpacking_DeletesWhatItLeft_ButNothingElse()
    {
        var id = (await bed.Files.IdentifyAsync(backup, Token)).LibraryId!.Value.Value;
        string Partial(Guid library) => Path.Combine(Parent, $"mfcrestore-{library:N}-{Guid.NewGuid():N}.partial");
        var (left, running, other) = (Partial(id), Partial(id), Partial(Guid.NewGuid()));
        foreach (var folder in new[] { left, running, other })
        {
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "library.db"), "half", Token);
        }

        using var held = LibraryLock.Acquire(LibraryLayout.FromDirectory(running), LibraryTestBed.Start);

        Assert.True((await RestoreAsync(backup)).Succeeded);
        Assert.Equal(new[] { "Work.mfc", Path.GetFileName(running), Path.GetFileName(other) }.Order(StringComparer.Ordinal), Entries(Parent));
    }

    [Fact]
    public async Task RestoreAsNew_AfterAKillBeforeOpening_TheLibraryIsWhole()
    {
        // The command's own steps up to there, so nothing cleans up.
        Assert.Equal(Target, await bed.Files.CreateLibraryAsync(backup, Parent, "Work", [], cancellationToken: Token));

        var again = await RestoreAsync(backup);
        Assert.Equal((RestoreLibraryAsNewFailure.Location, LibraryLocationError.AlreadyExists), (again.Failure, again.LocationError));
        Assert.True((await bed.SendAsync(new OpenLibraryCommand(Target), Token)).Succeeded);
        Assert.Equal("2 items, cover cccc", await bed.DescribeOpenAsync());
    }

    private static string[] Entries(string folder) =>
        [.. Directory.GetFileSystemEntries(folder).Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal)];

    private Task<RestoreLibraryAsNewResult> RestoreAsync(
        string path,
        Action<RestoreLibraryProgress>? onProgress = null,
        string name = "Work",
        CancellationToken? cancellationToken = null) =>
        bed.SendAsync(
            new RestoreLibraryAsNewCommand(path, Parent, name, onProgress is null ? null : new RestoreTestBed.Reporter(onProgress)),
            cancellationToken ?? Token);

    private void AssertNothingLeft(bool folderExisted = false)
    {
        Assert.Same(open, bed.Session.Current);
        Assert.Equal(folderExisted, Directory.Exists(bed.Temporary.Combine("new")));
        if (folderExisted)
        {
            Assert.Equal(["Work.mfc"], Entries(Parent));
            Assert.Empty(Entries(Target));
        }
    }
}
