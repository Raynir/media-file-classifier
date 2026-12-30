#pragma warning disable RS0030 // wall-clock reads in test data or the real clock for the code under test, MFC-1137
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.Libraries;
using MediaFileClassifier.Testing.Libraries;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// Tests for <see cref="LibraryDeleter"/> (E02-S07-T01): only the library's own files go; unknown files and media
/// files survive, inside the library folder and next to it.
/// </summary>
public sealed class LibraryDeleterTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private const string CoverName = "0123456789abcdef0123456789abcdef.webp";
    private const string SearchImageName = "fedcba9876543210fedcba9876543210.webp";

    private static LibraryDeleter NewDeleter() => new(TimeProvider.System, NullLogger<LibraryDeleter>.Instance);

    [Fact]
    public async Task Delete_RemovesEveryKnownFile_AndTheEmptyFolder()
    {
        await using var bed = await LibraryTestBed.CreateAsync();
        var layout = bed.Library.Layout;
        await bed.Library.DisposeAsync();
        WriteKnownFiles(layout);

        var result = await NewDeleter().DeleteAsync(layout.RootDirectory, Token);

        Assert.True(result.FolderRemoved);
        Assert.Equal(bed.Library.Library.Id, result.LibraryId);
        Assert.Empty(result.KeptEntries);
        Assert.False(Directory.Exists(layout.RootDirectory));
        Assert.True(Directory.Exists(bed.Temporary.ParentDirectory));
    }

    [Fact]
    public async Task Delete_UnknownFilesInsideTheLibraryFolder_Survive_AndTheFolderStays()
    {
        await using var bed = await LibraryTestBed.CreateAsync();
        var layout = bed.Library.Layout;
        await bed.Library.DisposeAsync();
        WriteKnownFiles(layout);
        string[] unknown =
        [
            Path.Combine(layout.RootDirectory, "notes.txt"),
            Path.Combine(layout.RootDirectory, "library.db.bak"),
            Path.Combine(layout.RootDirectory, "Photos", "IMG_0001.jpg"),
            Path.Combine(layout.RootDirectory, "Photos", "clip.mp4"),
            Path.Combine(layout.ThumbnailsDirectory, "mine.webp"),
            Path.Combine(layout.ThumbnailsDirectory, "a7", "holiday.webp"),
            Path.Combine(layout.ThumbnailsDirectory, "a7", "019a3b2c-0000-7000-8000-0000000000a7-256.webp.txt"),
            Path.Combine(layout.ThumbnailsDirectory, "custom", "019a3b2c-0000-7000-8000-0000000000a7-256.webp"),
            Path.Combine(layout.BackupsDirectory, "my-backup.db"),
            Path.Combine(layout.ImportsDirectory, "mine.mfcpkg"),
            Path.Combine(layout.BackupsDirectory, "library-v3.db"),
            Path.Combine(layout.CoversDirectory, "my-cover.png"),
            Path.Combine(layout.CoversDirectory, "0123456789abcdef0123456789abcdef.png"),
            Path.Combine(layout.SearchImagesDirectory, "holiday.webp"),
            Path.Combine(layout.SearchImagesDirectory, "sub", CoverName),
        ];
        foreach (var file in unknown)
        {
            WriteFile(file);
        }

        var result = await NewDeleter().DeleteAsync(layout.RootDirectory, Token);

        Assert.False(result.FolderRemoved);
        Assert.All(unknown, file => Assert.True(File.Exists(file), file));
        Assert.Equal(["backups", "covers", "imports", "library.db.bak", "notes.txt", "Photos", "search-images", "thumbnails"], result.KeptEntries);
        Assert.False(File.Exists(layout.GetCoverPath(CoverName)));
        Assert.False(File.Exists(layout.GetSearchImagePath(SearchImageName)));
        Assert.Empty(Directory.EnumerateFiles(layout.CoversDirectory, "*.tmp"));
        Assert.Empty(Directory.EnumerateFiles(layout.SearchImagesDirectory, "*.tmp"));
        Assert.False(File.Exists(layout.DatabasePath));
        Assert.False(File.Exists(layout.LockFilePath));
        Assert.False(File.Exists(ThumbnailOf(layout, 0xa7)));
        Assert.False(Directory.Exists(Path.Combine(layout.ThumbnailsDirectory, "0f")));
        Assert.Empty(Directory.EnumerateFiles(layout.BackupsDirectory, "library-v1-*"));
        Assert.Equal([Path.Combine(layout.ImportsDirectory, "mine.mfcpkg")], Directory.EnumerateFiles(layout.ImportsDirectory));
    }

    [Fact]
    public async Task Delete_MediaFilesNextToTheLibraryFolder_Survive()
    {
        await using var bed = await LibraryTestBed.CreateAsync();
        var layout = bed.Library.Layout;
        await bed.Library.DisposeAsync();
        var parent = bed.Temporary.ParentDirectory;
        string[] media =
        [
            Path.Combine(parent, "IMG_0001.jpg"),
            Path.Combine(parent, "library.db"),
            Path.Combine(parent, "thumbnails", "019a3b2c-0000-7000-8000-0000000000a7-256.webp"),
            Path.Combine(parent, "Other.mfc", "library.db"),
        ];
        foreach (var file in media)
        {
            WriteFile(file);
        }

        var result = await NewDeleter().DeleteAsync(layout.RootDirectory, Token);

        Assert.True(result.FolderRemoved);
        Assert.All(media, file => Assert.True(File.Exists(file), file));
    }

    [Fact]
    public async Task Delete_LibraryOpenElsewhere_ThrowsInUse_AndDeletesNothing()
    {
        await using var bed = await LibraryTestBed.CreateAsync();
        var layout = bed.Library.Layout;
        var thumbnail = ThumbnailOf(layout, 0x3c);
        WriteFile(thumbnail);

        var exception = await Assert.ThrowsAsync<LibraryOpenException>(() => NewDeleter().DeleteAsync(layout.RootDirectory, Token));

        Assert.Equal(LibraryOpenError.InUse, exception.Error);
        Assert.True(File.Exists(layout.DatabasePath));
        Assert.True(File.Exists(thumbnail));
    }

    [Fact]
    public async Task Delete_DatabaseCantBeDeleted_ThrowsNotWritable_AndDeletesNothing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses to delete a file that's open.");
        await using var bed = await LibraryTestBed.CreateAsync();
        var layout = bed.Library.Layout;
        await bed.Library.DisposeAsync();
        var thumbnail = ThumbnailOf(layout, 0x3c);
        WriteFile(thumbnail);

        LibraryOpenException exception;
        using (new FileStream(layout.DatabasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            exception = await Assert.ThrowsAsync<LibraryOpenException>(() => NewDeleter().DeleteAsync(layout.RootDirectory, Token));
        }

        Assert.Equal(LibraryOpenError.NotWritable, exception.Error);
        Assert.True(File.Exists(layout.DatabasePath));
        Assert.True(File.Exists(thumbnail));
    }

    [Fact]
    public async Task Delete_NoDatabaseAndNoLibraryFiles_ThrowsNotFound_AndDeletesNothing()
    {
        using var temporary = TemporaryLibrary.Reserve("Gone");
        var notes = Path.Combine(temporary.LibraryDirectory, "notes.txt");
        WriteFile(notes);

        var exception = await Assert.ThrowsAsync<LibraryOpenException>(() => NewDeleter().DeleteAsync(temporary.LibraryDirectory, Token));

        Assert.Equal(LibraryOpenError.NotFound, exception.Error);
        Assert.True(File.Exists(notes));
    }

    [Fact]
    public async Task Delete_ADatabaseThatIsntALibrary_ThrowsNotALibrary_AndDeletesNothing()
    {
        using var temporary = TemporaryLibrary.Create("Other");
        var layout = LibraryLayout.FromDirectory(temporary.LibraryDirectory);
        var thumbnail = ThumbnailOf(layout, 0x3c);
        WriteFile(thumbnail);

        var exception = await Assert.ThrowsAsync<LibraryOpenException>(() => NewDeleter().DeleteAsync(layout.RootDirectory, Token));

        Assert.Equal(LibraryOpenError.NotALibrary, exception.Error);
        Assert.True(File.Exists(layout.DatabasePath));
        Assert.True(File.Exists(thumbnail));
        Assert.False(File.Exists(layout.LockFilePath));
    }

    [Fact]
    public async Task Delete_OnlyTheImportedPackageLeft_IsFinished()
    {
        var layout = LibraryLayout.For(Path.GetTempPath(), "import-left-" + Guid.NewGuid().ToString("N"));
        WriteFile(layout.ImportedPackagePath);

        var result = await NewDeleter().DeleteAsync(layout.RootDirectory, Token);

        Assert.True(result.FolderRemoved);
        Assert.False(Directory.Exists(layout.RootDirectory));
    }

    [Fact]
    public async Task Delete_ADeleteCutShort_IsFinished_AndUnknownFilesSurvive()
    {
        await using var bed = await LibraryTestBed.CreateAsync();
        var layout = bed.Library.Layout;
        await bed.Library.DisposeAsync();
        WriteKnownFiles(layout);
        File.Delete(layout.DatabasePath);
        var notes = Path.Combine(layout.RootDirectory, "notes.txt");
        WriteFile(notes);

        var preview = await NewDeleter().InspectAsync(layout.RootDirectory, Token);
        var result = await NewDeleter().DeleteAsync(layout.RootDirectory, Token);

        Assert.True(preview.IsPartial);
        Assert.Equal("test", preview.Name);
        Assert.Equal(["notes.txt"], result.KeptEntries);
        Assert.True(File.Exists(notes));
        Assert.False(Directory.Exists(layout.ThumbnailsDirectory));
        Assert.False(Directory.Exists(layout.BackupsDirectory));
        Assert.False(Directory.Exists(layout.CoversDirectory));
        Assert.False(Directory.Exists(layout.SearchImagesDirectory));
        Assert.False(File.Exists(layout.LockFilePath));
    }

    [Theory]
    [InlineData("covers")]
    [InlineData("search-images")]
    public async Task Delete_ADeleteCutShortAfterEverythingButOnePictureFolder_IsStillFinished(string folder)
    {
        await using var bed = await LibraryTestBed.CreateAsync();
        var layout = bed.Library.Layout;
        await bed.Library.DisposeAsync();
        File.Delete(layout.DatabasePath);
        File.Delete(layout.LockFilePath);
        Directory.Delete(layout.ThumbnailsDirectory, recursive: true);
        var picture = Path.Combine(layout.RootDirectory, folder, folder == "covers" ? CoverName : SearchImageName);
        WriteFile(picture);

        var preview = await NewDeleter().InspectAsync(layout.RootDirectory, Token);
        var result = await NewDeleter().DeleteAsync(layout.RootDirectory, Token);

        Assert.True(preview.IsPartial);
        Assert.True(result.FolderRemoved);
        Assert.False(File.Exists(picture));
    }

    [Fact]
    public async Task Delete_AFolderWithoutDatabaseThatIsntAMfcFolder_ThrowsNotFound()
    {
        using var temporary = TemporaryLibrary.Reserve("Gone");
        var folder = Path.Combine(temporary.ParentDirectory, "Photos");
        var thumbnail = Path.Combine(folder, "thumbnails", "3c", "019a3b2c-0000-7000-8000-00000000003c-256.webp");
        WriteFile(thumbnail);

        var exception = await Assert.ThrowsAsync<LibraryOpenException>(() => NewDeleter().DeleteAsync(folder, Token));

        Assert.Equal(LibraryOpenError.NotFound, exception.Error);
        Assert.True(File.Exists(thumbnail));
    }

    [Fact]
    public async Task Inspect_ClosedLibrary_ReturnsItsNameAndItemCount_AndLeavesItOpenable()
    {
        await using var bed = await LibraryTestBed.CreateAsync();
        MediaItem[] items = [bed.NewItem(1), bed.NewItem(2), bed.NewItem(3), bed.NewItem(4)];
        await bed.Library.Items.AddRangeAsync(items, Token);
        await using (var db = await new LibraryConnectionFactory(bed.Temporary.DatabasePath).CreateContextAsync(cancellationToken: Token))
        {
            // The last two are a RAW and JPEG pair, which counts as one item.
            db.ItemPairs.Add(new ItemPair(items[3].Id, items[2].Id, LibraryTestBed.Start));
            await db.SaveChangesAsync(Token);
        }

        bed.ReleaseConnections();
        await bed.Library.DisposeAsync();

        var preview = await NewDeleter().InspectAsync(bed.Temporary.LibraryDirectory, Token);

        Assert.Equal(new LibraryDeletionPreview("test", 3), preview);
        await bed.OpenAgainAsync();
        Assert.Equal(4, await bed.Library.Items.CountAsync(Token));
    }

    [Fact]
    public async Task Inspect_LibraryOpenElsewhere_ThrowsInUse()
    {
        await using var bed = await LibraryTestBed.CreateAsync();

        var exception = await Assert.ThrowsAsync<LibraryOpenException>(() => NewDeleter().InspectAsync(bed.Temporary.LibraryDirectory, Token));

        Assert.Equal(LibraryOpenError.InUse, exception.Error);
    }

    [Theory]
    [InlineData("019a3b2c-0000-7000-8000-0000000000a7-256.webp", true)]
    [InlineData("019A3B2C-0000-7000-8000-0000000000A7-512.WEBP", true)]
    [InlineData("019a3b2c-0000-7000-8000-0000000000a7-frame-12.webp", true)]
    [InlineData("019a3b2c-0000-7000-8000-0000000000a7-256.webp.0123456789abcdef0123456789abcdef.tmp", true)]
    [InlineData("019a3b2c-0000-7000-8000-0000000000a7-frame-0.webp.0123456789abcdef0123456789abcdef.tmp", true)]
    [InlineData("019a3b2c-0000-7000-8000-0000000000a7.webp", false)]
    [InlineData("019a3b2c-0000-7000-8000-0000000000a7-256.jpg", false)]
    [InlineData("019a3b2c-0000-7000-8000-0000000000a7-256.webp.tmp", false)]
    [InlineData("holiday-256.webp", false)]
    [InlineData("IMG_0001.webp", false)]
    public void IsThumbnailFile_MatchesOnlyTheAppsNames(string name, bool known) =>
        Assert.Equal(known, LibraryFiles.IsThumbnailFile(name));

    [Theory]
    [InlineData("library-v3-20261030-120000-000.db", true)]
    [InlineData("library-v12-20261030-120000-000.db-wal", true)]
    [InlineData("library-damaged-20261030-120000-000.db", true)]
    [InlineData("library-damaged-20261030-120000-000.db-shm", true)]
    [InlineData("library-v3.db", false)]
    [InlineData("library.db", false)]
    [InlineData("library-v3-20261030-120000-000.db.bak", false)]
    [InlineData("my-backup.db", false)]
    [InlineData("Family photos 2026-12-24 1405.mfcbackup", false)]
    [InlineData("Family photos 2026-12-24 1405 auto.mfcbackup", false)]
    public void IsBackupFile_MatchesOnlyTheAppsNames(string name, bool known) =>
        Assert.Equal(known, LibraryFiles.IsBackupFile(name));

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef.webp", true)]
    [InlineData("0123456789ABCDEF0123456789ABCDEF.WEBP", true)]
    [InlineData("0123456789abcdef0123456789abcdef.webp.tmp", true)]
    [InlineData("0123456789abcdef0123456789abcdef.png", false)]
    [InlineData("0123456789abcdef0123456789abcdef.webp.bak", false)]
    [InlineData("0123456789abcdef0123456789abcde.webp", false)]
    [InlineData("0123456789abcdef0123456789abcdef0.webp", false)]
    [InlineData("my-cover.webp", false)]
    [InlineData(".webp", false)]
    public void IsPictureCopyFile_MatchesOnlyTheAppsNames(string name, bool known) =>
        Assert.Equal(known, LibraryFiles.IsPictureCopyFile(name));

    [Theory]
    [InlineData("last.mfcpkg", true)]
    [InlineData("last.mfcpkg-journal", true)]
    [InlineData("last.mfcpkg.partial", true)]
    [InlineData("LAST.MFCPKG.partial-wal", true)]
    [InlineData("my.mfcpkg", false)]
    [InlineData("pending-backups.txt", true)]
    [InlineData("pending-backups.txt.partial", true)]
    [InlineData("Pending-Backups.TXT", true)]
    [InlineData("pending-backups.txt.bak", false)]
    [InlineData("last.mfcpkg.bak", false)]
    [InlineData("my last.mfcpkg", false)]
    public void IsImportFile_MatchesOnlyTheAppsNames(string name, bool known) =>
        Assert.Equal(known, LibraryFiles.IsImportFile(name));

    [Theory]
    [InlineData("a7", true)]
    [InlineData("0F", true)]
    [InlineData("a", false)]
    [InlineData("a7b", false)]
    [InlineData("zz", false)]
    public void IsThumbnailShard_MatchesTwoHexDigits(string name, bool known) =>
        Assert.Equal(known, LibraryFiles.IsThumbnailShard(name));

    private static string ThumbnailOf(LibraryLayout layout, int tail) =>
        layout.GetThumbnailPath(new(Guid.Parse($"019a3b2c-0000-7000-8000-0000000000{tail:x2}")), ThumbnailSize.Small);

    /// <summary>
    /// Writes one of each file the app puts in a library folder, as an open library and its jobs would leave them.
    /// </summary>
    private static void WriteKnownFiles(LibraryLayout layout)
    {
        var id = new Domain.Identity.Id<Domain.Media.MediaItem>(Guid.Parse("019a3b2c-0000-7000-8000-0000000000a7"));
        WriteFile(layout.GetThumbnailPath(id, ThumbnailSize.Small));
        WriteFile(layout.GetThumbnailPath(id, ThumbnailSize.Large));
        WriteFile(layout.GetKeyframeThumbnailPath(id, 2));
        WriteFile(layout.GetThumbnailPath(id, ThumbnailSize.Small) + ".0123456789abcdef0123456789abcdef.tmp");
        WriteFile(ThumbnailOf(layout, 0x0f));
        WriteFile(layout.DatabasePath + "-wal");
        WriteFile(layout.DatabasePath + "-shm");
        WriteFile(layout.DatabasePath + ".restoring");
        WriteFile(Path.Combine(layout.BackupsDirectory, "library-v1-20261030-120000-000.db"));
        WriteFile(Path.Combine(layout.BackupsDirectory, "library-damaged-20261030-120000-000.db"));
        WriteFile(Path.Combine(layout.BackupsDirectory, "library-damaged-20261030-120000-000.db-wal"));
        WriteFile(layout.ImportedPackagePath);
        WriteFile(layout.PartialImportedPackagePath);
        WriteFile(layout.PendingImportBackupsPath);
        WriteFile(layout.GetCoverPath(CoverName));
        WriteFile(layout.GetCoverPath(CoverName) + ".tmp");
        WriteFile(layout.GetSearchImagePath(SearchImageName));
        WriteFile(layout.GetSearchImagePath(SearchImageName) + ".tmp");
    }

    private static void WriteFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }
}
