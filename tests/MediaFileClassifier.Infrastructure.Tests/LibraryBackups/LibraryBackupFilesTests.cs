using System.IO.Compression;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.DataAccess.LibraryBackups;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Timing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryBackups;

/// <summary>
/// Library backups on a real library (MFC-362, D1013).
/// </summary>
public sealed class LibraryBackupFilesTests : IAsyncLifetime
{
    private const string Cover = "0123456789abcdef0123456789abcdef.webp";
    private const string SearchPicture = "fedcba9876543210fedcba9876543210.webp";
    private const string Thumbnail = "0192f0c1-2345-7000-8000-0000000000a7-256.webp";

    // Not the time zone of the machine, which is UTC on CI.
    private readonly ManualClock clock = new(LibraryTestBed.Start, TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(7), "test", "test"));
    private readonly TemporaryFolder temporary = new();
    private LibraryTestBed bed = null!;
    private LibraryBackupFiles files = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Folder => temporary.Combine("backups", "Family photos");

    private LibraryLayout Layout => bed.Library.Layout;

    public async ValueTask InitializeAsync()
    {
        bed = await LibraryTestBed.CreateAsync();
        files = new LibraryBackupFiles(bed.Store, clock, NullLogger<LibraryBackupFiles>.Instance);
    }

    public async ValueTask DisposeAsync()
    {
        await bed.DisposeAsync();
        temporary.Dispose();
    }

    [Fact]
    public async Task Write_MakesOneNamedFile_WhoseInfoDescribesTheLibrary()
    {
        await AddItemsAsync(1, 7);

        var backup = await WriteAsync();

        Assert.Equal([backup.Path], Directory.EnumerateFileSystemEntries(Folder));
        Assert.Equal("test 2026-10-30 1900.mfcbackup", Path.GetFileName(backup.Path));
        Assert.Equal(new FileInfo(backup.Path).Length, backup.SizeBytes);
        Assert.Equal(bed.Library.Library.Id, backup.Info.LibraryId);
        Assert.Equal("test", backup.Info.LibraryName);
        Assert.Equal(LibraryTestBed.Start, backup.Info.CreatedAt);
        Assert.Equal(TimeSpan.FromHours(7), backup.Info.CreatedAt.Offset);
        Assert.Equal(Library.CurrentSchemaVersion, backup.Info.SchemaVersion);
        Assert.Equal(7, backup.Info.ItemCount);
        Assert.False(backup.Info.IsAutomatic);
        Assert.False(backup.Info.HasThumbnails);
        Assert.NotEmpty(backup.Info.AppVersion);
        var reading = await files.ReadInfoAsync(backup.Path, Token);
        Assert.Equal(new LibraryBackupReading(LibraryBackupState.Ok, backup.Info), reading);
        Assert.Equal(reading, await files.CheckAsync(backup.Path, cancellationToken: Token));
    }

    [Fact]
    public async Task Estimate_CountsTheParts_AsTheBackupWouldTakeThem()
    {
        await AddItemsAsync(1, 3);
        var empty = await files.EstimateAsync(bed.Library, Token);
        Assert.True(empty.DatabaseBytes > 0);
        Assert.Equal((0L, 0L), (empty.PictureBytes, empty.ThumbnailBytes));
        WriteLibraryFile(Layout.CoversDirectory, Cover, "cover");
        WriteLibraryFile(Layout.CoversDirectory, Cover + ".tmp", "unfinished");
        WriteLibraryFile(Layout.CoversDirectory, "mine.webp", "not the app's");
        WriteLibraryFile(Layout.SearchImagesDirectory, SearchPicture, "search");
        WriteLibraryFile(Path.Combine(Layout.ThumbnailsDirectory, "a7"), Thumbnail, "thumbnail");

        var estimate = await files.EstimateAsync(bed.Library, Token);

        Assert.Equal("cover".Length + "search".Length, estimate.PictureBytes);
        Assert.Equal("thumbnail".Length, estimate.ThumbnailBytes);
        Assert.Equal(estimate.DatabaseBytes + estimate.PictureBytes, estimate.SizeBytes(includeThumbnails: false));
        Assert.Equal(estimate.SizeBytes(false) + "thumbnail".Length, estimate.SizeBytes(includeThumbnails: true));
        Assert.Equal(estimate.SizeBytes(true) + estimate.DatabaseBytes, estimate.RequiredBytes(includeThumbnails: true));
    }

    [Fact]
    public async Task Estimate_Cancelled_Throws()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => files.EstimateAsync(bed.Library, cancelled.Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Extract_GivesALibraryFolderWithTheChosenParts(bool thumbnails)
    {
        await AddItemsAsync(1, 5);
        WriteLibraryFile(Layout.CoversDirectory, Cover, "cover");
        WriteLibraryFile(Layout.CoversDirectory, Cover + ".tmp", "unfinished");
        WriteLibraryFile(Layout.CoversDirectory, "mine.webp", "not the app's");
        WriteLibraryFile(Layout.SearchImagesDirectory, SearchPicture, "search");
        WriteLibraryFile(Path.Combine(Layout.ThumbnailsDirectory, "a7"), Thumbnail, "thumbnail");
        var madeAt = new DateTime(2025, 7, 1, 10, 20, 30, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(Layout.ThumbnailsDirectory, "a7", Thumbnail), madeAt);

        var backup = await WriteAsync(includeThumbnails: thumbnails);
        var library = temporary.Combine("restored.mfc");
        var reading = await files.ExtractAsync(backup.Path, library, cancellationToken: Token);

        Assert.Equal(LibraryBackupState.Ok, reading.State);
        string[] expected =
        [
            Path.Combine("covers", Cover),
            "library.db",
            Path.Combine("search-images", SearchPicture),
            .. thumbnails ? [Path.Combine("thumbnails", "a7", Thumbnail)] : Array.Empty<string>(),
        ];
        Assert.Equal(expected, Directory.EnumerateFiles(library, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(library, path)).Order(StringComparer.Ordinal));
        Assert.Equal("cover", await File.ReadAllTextAsync(Path.Combine(library, "covers", Cover), Token));
        Assert.Equal(thumbnails, backup.Info.HasThumbnails);
        if (thumbnails)
        {
            Assert.Equal(madeAt, File.GetLastWriteTimeUtc(Path.Combine(library, "thumbnails", "a7", Thumbnail)));
        }

        Assert.Equal(5, await OpenAndCountAsync(library));
    }

    [Fact]
    public async Task Write_WhileItemsAreAdded_HoldsTheMomentItStarted_AndPassesTheIntegrityCheck()
    {
        await AddItemsAsync(1, 50);
        await FillDatabaseAsync();
        var added = 0;

        // The callback runs inside the copy, so these writes surely happen while it reads.
        var progress = new Recorder(step =>
        {
            if (step is { Stage: LibraryBackupStage.CopyingDatabase, Fraction: > 0 and < 1 } && added < 20)
            {
                Task.Run(() => AddItemsAsync(100 + added, 5), Token).Wait(Token);
                added += 5;
            }
        });

        var backup = await WriteAsync(progress: progress);

        Assert.True(added > 0);
        Assert.Equal(50, backup.Info.ItemCount);
        var library = temporary.Combine("restored.mfc");
        await files.ExtractAsync(backup.Path, library, cancellationToken: Token);
        Assert.True((await bed.Store.CheckBackupAsync(Path.Combine(library, "library.db"), Token)).IsOk);
        Assert.Equal(50, await OpenAndCountAsync(library));
        Assert.Equal(50 + added, (await bed.Library.Items.GetPageAsync(0, 200, Token)).Count);
    }

    [Fact]
    public async Task Write_ReportsTheStagesInOrder_WithGrowingFractions()
    {
        await FillDatabaseAsync();
        var progress = new Recorder();

        await WriteAsync(progress: progress);

        Assert.Equal(
            [LibraryBackupStage.CopyingDatabase, LibraryBackupStage.Packing, LibraryBackupStage.Checking],
            progress.Steps.Select(step => step.Stage).Distinct());
        Assert.Equal(progress.Steps.Select(step => step.Stage).Order(), progress.Steps.Select(step => step.Stage));
        var copying = progress.Steps.Where(step => step.Stage == LibraryBackupStage.CopyingDatabase).Select(step => step.Fraction).ToList();
        Assert.Null(copying[0]);
        Assert.Contains(copying, part => part is > 0 and < 1);
        Assert.Equal(1, copying[^1]);
        Assert.Equal(copying.Skip(1).Order(), copying.Skip(1));
        var packing = progress.Steps.Where(step => step.Stage == LibraryBackupStage.Packing).Select(step => step.Fraction).ToList();
        Assert.Equal(0, packing[0]);
        Assert.Equal(1, packing[^1]);
    }

    [Theory]
    [InlineData(LibraryBackupStage.CopyingDatabase)]
    [InlineData(LibraryBackupStage.Packing)]
    [InlineData(LibraryBackupStage.Checking)]
    public async Task Write_CancelledInAnyStage_StopsAndLeavesNothing(LibraryBackupStage stage)
    {
        await FillDatabaseAsync();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var progress = new Recorder(step =>
        {
            if (step.Stage == stage && (stage == LibraryBackupStage.Checking || step.Fraction > 0))
            {
                cancellation.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => files.WriteAsync(bed.Library, Options(), progress, cancellation.Token));

        Assert.Empty(Directory.EnumerateFileSystemEntries(Folder));

        // It stopped in that stage instead of finishing it, and the connection still works.
        Assert.Equal(stage, progress.Steps[^1].Stage);
        Assert.NotEqual(1, progress.Steps[^1].Fraction);
        Assert.True((await bed.Library.Maintenance.CheckIntegrityAsync(Token)).IsOk);
        await WriteAsync();
    }

    [Fact]
    public async Task Write_LibraryClosedDuringTheCopy_IsCancelled_AndLetsGoOfTheDatabase()
    {
        await FillDatabaseAsync();
        Task? closing = null;
        var progress = new Recorder(step =>
        {
            if (step is { Stage: LibraryBackupStage.CopyingDatabase, Fraction: > 0 })
            {
                closing ??= bed.Library.DisposeAsync().AsTask();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WriteAsync(progress: progress));
        await closing!;

        Assert.Empty(Directory.EnumerateFileSystemEntries(Folder));

        // Nothing holds the database any more: it can be opened by one owner only.
        await using var exclusive = new FileStream(Layout.DatabasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public async Task Write_PictureThatCantBeRead_IsLeftOut()
    {
        if (!OperatingSystem.IsWindows())
        {
            // Other systems only advise against reading a locked range.
            return;
        }

        WriteLibraryFile(Layout.CoversDirectory, Cover, "locked part");
        WriteLibraryFile(Layout.SearchImagesDirectory, SearchPicture, "search");

        // It opens, but a read of the locked range fails.
        await using var locked = new FileStream(Path.Combine(Layout.CoversDirectory, Cover), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        locked.Lock(0, locked.Length);

        var backup = await WriteAsync();

        using var archive = ZipFile.OpenRead(backup.Path);
        Assert.Null(archive.GetEntry("covers/" + Cover));
        Assert.NotNull(archive.GetEntry("search-images/" + SearchPicture));
    }

    [Fact]
    public async Task Write_CoverReplacedDuringTheCopy_KeepsTheOneTheDatabaseNames()
    {
        await FillDatabaseAsync();
        WriteLibraryFile(Layout.CoversDirectory, Cover, "old");
        var added = "a" + Cover[1..];
        var progress = new Recorder(step =>
        {
            if (step is { Stage: LibraryBackupStage.CopyingDatabase, Fraction: 1 })
            {
                WriteLibraryFile(Layout.CoversDirectory, added, "new");
                File.Delete(Path.Combine(Layout.CoversDirectory, Cover));
            }
        });

        var backup = await WriteAsync(progress: progress);

        using var archive = ZipFile.OpenRead(backup.Path);
        Assert.NotNull(archive.GetEntry("covers/" + Cover));
        Assert.NotNull(archive.GetEntry("covers/" + added));
    }

    [Fact]
    public async Task Write_LeavesOutUnfinishedJobsOfTheGivenTypesOnly()
    {
        foreach (var type in new[] { "package.import", "package.export", "analysis" })
        {
            var job = new ProcessingJob
            {
                Id = Id<ProcessingJob>.New(),
                Type = type,
                Description = type,
                State = ProcessingJobState.Running,
                CreatedAt = LibraryTestBed.Start,
            };
            await bed.Library.Jobs.AddJobAsync(job, [WorkItem.Create(job.Id, null, "stage", ResourcePool.Io, 0, null, LibraryTestBed.Start)], Token);
        }

        var backup = await files.WriteAsync(bed.Library, Options() with { LeaveOutUnfinishedJobs = ["package.import", "package.export"] }, null, Token);

        var library = temporary.Combine("restored.mfc");
        await files.ExtractAsync(backup.Path, library, cancellationToken: Token);
        await using var restored = await bed.Store.OpenAsync(library, Token);
        Assert.Equal(["analysis"], (await restored.Jobs.GetUnfinishedJobsAsync(Token)).Select(job => job.Type));
        Assert.Equal(3, (await bed.Library.Jobs.GetUnfinishedJobsAsync(Token)).Count);
    }

    [Fact]
    public async Task Write_NameTaken_AddsANumber()
    {
        var first = await WriteAsync();
        var second = await WriteAsync();
        var third = await WriteAsync();

        Assert.Equal(Path.ChangeExtension(first.Path, null) + " (2).mfcbackup", second.Path);
        Assert.Equal(Path.ChangeExtension(first.Path, null) + " (3).mfcbackup", third.Path);
    }

    [Fact]
    public async Task Write_NotEnoughSpace_FailsBeforeWriting_WithTheMissingBytes()
    {
        files.FreeSpace = _ => 1000;

        var failure = await Assert.ThrowsAsync<LibraryBackupException>(() => WriteAsync());

        Assert.Equal(LibraryBackupProblem.NoSpace, failure.Problem);
        Assert.True(failure.MissingBytes > 0);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Folder));
    }

    [Fact]
    public async Task Write_DriveNotThere_IsFolderNotFound()
    {
        var used = DriveInfo.GetDrives().Select(drive => char.ToUpperInvariant(drive.Name[0])).ToHashSet();
        var free = "ZYXWVUTSRQPONMLKJIHGFED".First(letter => !used.Contains(letter));

        var failure = await Assert.ThrowsAsync<LibraryBackupException>(() => files.WriteAsync(bed.Library, Options() with { Folder = $@"{free}:\backups" }, null, Token));

        Assert.Equal(LibraryBackupProblem.FolderNotFound, failure.Problem);
    }

    [Theory]
    [InlineData(LibraryWriteProblem.NoSpace, LibraryBackupProblem.NoSpace)]
    [InlineData(LibraryWriteProblem.NotWritable, LibraryBackupProblem.NotWritable)]
    [InlineData(LibraryWriteProblem.Other, LibraryBackupProblem.Other)]
    public async Task Write_FailsWhilePacking_NamesTheReasonAndLeavesNothing(LibraryWriteProblem cause, LibraryBackupProblem problem)
    {
        Exception error = cause switch
        {
            LibraryWriteProblem.NoSpace => new IOException("The disk is full.", unchecked((int)0x80070070)),
            LibraryWriteProblem.NotWritable => new UnauthorizedAccessException(),
            _ => new IOException("Something else."),
        };
        var progress = new Recorder(step =>
        {
            if (step.Stage == LibraryBackupStage.Packing)
            {
                throw error;
            }
        });

        var failure = await Assert.ThrowsAsync<LibraryBackupException>(() => WriteAsync(progress: progress));

        Assert.Equal(problem, failure.Problem);
        Assert.Same(error, failure.InnerException);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Folder));
    }

    [Fact]
    public async Task Write_DatabaseCopyDamaged_FailsTheCheckAndLeavesNothing()
    {
        await FillDatabaseAsync();

        // The cover's bytes are the last ones packed, so the database copy is closed again by then.
        WriteLibraryFile(Layout.CoversDirectory, Cover, "cover");
        var progress = new Recorder(step =>
        {
            if (step is { Stage: LibraryBackupStage.Packing, Fraction: 1 })
            {
                using var copy = new FileStream(Directory.EnumerateFiles(Folder, "*.db.partial").Single(), FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                copy.Position = 8192;
                copy.Write(Enumerable.Repeat((byte)0xEE, 65536).ToArray());
            }
        });

        var failure = await Assert.ThrowsAsync<LibraryBackupException>(() => WriteAsync(progress: progress));

        Assert.Equal(LibraryBackupProblem.CheckFailed, failure.Problem);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Folder));
    }

    [Fact]
    public async Task Write_RemovesWhatAKilledBackupOfThisLibraryLeft_AndNothingElse()
    {
        Directory.CreateDirectory(Folder);
        var own = LibraryBackupNames.PartialNames(bed.Library.Library.Id);
        var other = LibraryBackupNames.PartialNames(Id<Library>.New());
        var inUse = LibraryBackupNames.PartialNames(bed.Library.Library.Id);
        string[] kept = [other.Backup, other.Database, inUse.Backup, inUse.Database, "mfcbackup-notes.partial", "notes.txt"];
        foreach (var name in kept.Concat([own.Backup, own.Database, own.Database + "-journal"]))
        {
            await File.WriteAllTextAsync(Path.Combine(Folder, name), "x", Token);
        }

        LibraryBackupFile backup;
        await using (new FileStream(Path.Combine(Folder, inUse.Backup), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            backup = await WriteAsync();
        }

        Assert.Equal(
            kept.Append(Path.GetFileName(backup.Path)).Order(StringComparer.Ordinal),
            Directory.EnumerateFiles(Folder).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task List_ShowsReadableBackups_NewestFirst_OfOneLibraryOrAll()
    {
        var old = await WriteAsync();
        clock.Advance(TimeSpan.FromDays(1));
        var automatic = await files.WriteAsync(bed.Library, Options() with { IsAutomatic = true }, null, Token);
        clock.Advance(TimeSpan.FromDays(1));
        var otherId = Id<Library>.New();
        var other = Path.Combine(Folder, "other.mfcbackup");
        WriteArchive(other, old.Info with { LibraryId = otherId, CreatedAt = clock.GetLocalNow() });
        WriteArchive(Path.Combine(Folder, "newer.mfcbackup"), old.Info with { FormatVersion = 2, CreatedAt = old.Info.CreatedAt.AddDays(-1) });
        await File.WriteAllTextAsync(Path.Combine(Folder, "text.mfcbackup"), "not a backup, but long enough to have a header", Token);
        await File.WriteAllBytesAsync(Path.Combine(Folder, "cut.mfcbackup"), (await File.ReadAllBytesAsync(old.Path, Token))[..5000], Token);
        File.Copy(old.Path, Path.Combine(Folder, "copy.zip"));

        var all = await files.ListAsync(Folder, null, Token);
        var own = await files.ListAsync(Folder, bed.Library.Library.Id, Token);

        Assert.Equal(["other.mfcbackup", Path.GetFileName(automatic.Path), Path.GetFileName(old.Path), "newer.mfcbackup"], all!.Select(backup => Path.GetFileName(backup.Path)));
        Assert.Equal([automatic.Path, old.Path, Path.Combine(Folder, "newer.mfcbackup")], own!.Select(backup => backup.Path));
        Assert.Equal([true, false, false], own!.Select(backup => backup.Info.IsAutomatic));
        Assert.EndsWith(" auto.mfcbackup", automatic.Path, StringComparison.Ordinal);
    }

    [Fact]
    public async Task List_MissingFolder_IsNull() =>
        Assert.Null(await files.ListAsync(temporary.Combine("nowhere"), null, Token));

    [Fact]
    public async Task Check_ChangedByte_IsDamaged_ThoughTheInfoIsFine()
    {
        var backup = await WriteAsync();
        var bytes = await File.ReadAllBytesAsync(backup.Path, Token);
        bytes[bytes.Length / 2] ^= 1;
        await File.WriteAllBytesAsync(backup.Path, bytes, Token);

        Assert.Equal(LibraryBackupState.Ok, (await files.ReadInfoAsync(backup.Path, Token)).State);
        var check = await files.CheckAsync(backup.Path, cancellationToken: Token);
        Assert.Equal(LibraryBackupState.Damaged, check.State);
        Assert.Equal(backup.Info, check.Info);
        Assert.Equal(LibraryBackupState.Damaged, (await files.ExtractAsync(backup.Path, temporary.Combine("out"), cancellationToken: Token)).State);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("no-checksums")]
    public async Task Check_PartsThatDontMatchTheChecksums_AreDamaged(string change)
    {
        var backup = await WriteAsync();
        using (var archive = ZipFile.Open(backup.Path, ZipArchiveMode.Update))
        {
            switch (change)
            {
                case "missing":
                    archive.GetEntry("library.db")!.Delete();
                    break;
                case "extra":
                    using (var writer = new StreamWriter(archive.CreateEntry("covers/" + Cover, CompressionLevel.NoCompression).Open()))
                    {
                        writer.Write("x");
                    }

                    break;
                default:
                    archive.GetEntry(LibraryBackupFormat.ChecksumsEntry)!.Delete();
                    break;
            }
        }

        Assert.Equal(LibraryBackupState.Damaged, (await files.CheckAsync(backup.Path, cancellationToken: Token)).State);
    }

    [Fact]
    public async Task Extract_NeverWritesOutsideTheFolder()
    {
        var info = (await WriteAsync()).Info;
        var path = temporary.Combine("prepared.mfcbackup");
        WriteArchive(path, info, "../evil.txt", "covers/../../evil.txt", "thumbnails/a7/evil.exe", "library.lock");

        var reading = await files.ExtractAsync(path, temporary.Combine("out"), cancellationToken: Token);

        Assert.Equal(LibraryBackupState.Ok, reading.State);
        Assert.Equal([temporary.Combine("out", "library.db")], Directory.EnumerateFiles(temporary.Combine("out"), "*", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(temporary.Path, "evil*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Read_OtherKindsOfFiles_SayWhatTheyAre()
    {
        var info = (await WriteAsync()).Info;
        var text = temporary.Combine("text.mfcbackup");
        await File.WriteAllTextAsync(text, string.Empty, Token);
        var zip = temporary.Combine("zip.mfcbackup");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            archive.CreateEntry("readme.txt");
        }

        var newerSchema = temporary.Combine("schema.mfcbackup");
        WriteArchive(newerSchema, info with { SchemaVersion = Library.CurrentSchemaVersion + 1 });

        Assert.Equal(LibraryBackupState.NotABackup, (await files.CheckAsync(text, cancellationToken: Token)).State);
        Assert.Equal(LibraryBackupState.NotABackup, (await files.CheckAsync(zip, cancellationToken: Token)).State);
        var newer = await files.CheckAsync(newerSchema, cancellationToken: Token);
        Assert.Equal(LibraryBackupState.NewerVersion, newer.State);
        Assert.Equal(Library.CurrentSchemaVersion + 1, newer.Info!.SchemaVersion);
    }

    [Theory]
    [InlineData("Family: 2026/27?", "Family_ 2026_27_ 2026-12-24 1405.mfcbackup")]
    [InlineData("Фото", "Фото 2026-12-24 1405.mfcbackup")]
    public void FileName_ReplacesWhatWindowsDoesntAllow(string library, string expected) =>
        Assert.Equal(expected, LibraryBackupNames.FileName(library, new DateTimeOffset(2026, 12, 24, 14, 5, 59, TimeSpan.FromHours(7)), isAutomatic: false, attempt: 1));

    [Fact]
    public void FileName_LongName_IsCutBetweenCharacters()
    {
        var name = LibraryBackupNames.FileName(new string('a', 99) + "😀😀", clock.GetUtcNow(), isAutomatic: true, attempt: 2);

        Assert.Equal(new string('a', 99) + " 2026-10-30 1200 auto (2).mfcbackup", name);
    }

    // A small valid backup with any info part, whose checksums match.
    internal static void WriteArchive(string path, LibraryBackupInfo info, params string[] extraEntries)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var checksums = new System.Text.StringBuilder();
        Add(LibraryBackupFormat.InfoEntry, LibraryBackupInfoJson.Serialize(info));
        foreach (var name in extraEntries.Prepend("library.db"))
        {
            Add(name, [1, 2, 3]);
        }

        using var writer = new StreamWriter(archive.CreateEntry(LibraryBackupFormat.ChecksumsEntry, CompressionLevel.NoCompression).Open());
        writer.Write(checksums);

        void Add(string name, byte[] content)
        {
            using var entry = archive.CreateEntry(name, CompressionLevel.NoCompression).Open();
            entry.Write(content);
            checksums.Append(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content))).Append("  ").Append(name).Append('\n');
        }
    }

    private static void WriteLibraryFile(string directory, string name, string content)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, name), content);
    }

    private LibraryBackupOptions Options() => new(Folder, IncludeThumbnails: false, IsAutomatic: false, LeaveOutUnfinishedJobs: []);

    private Task<LibraryBackupFile> WriteAsync(bool includeThumbnails = false, IProgress<LibraryBackupProgress>? progress = null) =>
        files.WriteAsync(bed.Library, Options() with { IncludeThumbnails = includeThumbnails }, progress, Token);

    private async Task AddItemsAsync(int first, int count)
    {
        for (var number = first; number < first + count; number++)
        {
            await bed.Library.Items.AddAsync(bed.NewItem(number), Token);
        }
    }

    // Enough data that the copy is written in many steps.
    private async Task FillDatabaseAsync()
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Layout.DatabasePath, Pooling = false }.ToString());
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE filler AS
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 60000)
            SELECT i, randomblob(200) AS data FROM n
            """;
        await command.ExecuteNonQueryAsync(Token);
    }

    private async Task<int> OpenAndCountAsync(string directory)
    {
        await using var library = await bed.Store.OpenAsync(directory, Token);
        Assert.True((await library.Maintenance.CheckIntegrityAsync(Token)).IsOk);
        return (await library.Items.GetPageAsync(0, 500, Token)).Count;
    }

    private sealed class Recorder(Action<LibraryBackupProgress>? onStep = null) : IProgress<LibraryBackupProgress>
    {
        public List<LibraryBackupProgress> Steps { get; } = [];

        public void Report(LibraryBackupProgress value)
        {
            Steps.Add(value);
            onStep?.Invoke(value);
        }
    }
}
