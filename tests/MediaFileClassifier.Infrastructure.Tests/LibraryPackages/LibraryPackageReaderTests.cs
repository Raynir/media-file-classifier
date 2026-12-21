using System.Security.Cryptography;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;
using MediaFileClassifier.Infrastructure.Paths;
using MediaFileClassifier.Testing.Files;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using T = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.LibraryPackageFormat.Tables;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Test SQL from constants.")]
public sealed class LibraryPackageReaderTests : IAsyncLifetime
{
    /// <summary>
    /// Turns a 1.0 package into a synthetic format 0.3: a renamed column and a manifest key that 0.x didn't have.
    /// </summary>
    private const string MakeFormat03 = $"""
        ALTER TABLE {T.Keyframes} RENAME COLUMN keyframe_index TO idx;
        DELETE FROM {T.Manifest} WHERE key = 'app_platform';
        UPDATE {T.Manifest} SET value = '0.3' WHERE key = 'format_version';
        """;

    private readonly TemporaryFolder output = new();
    private readonly TemporaryFolder appData = new();
    private SamplePackageLibrary sample = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Package => output.Combine("sample" + LibraryPackageFormat.Extension);

    public async ValueTask InitializeAsync()
    {
        sample = await SamplePackageLibrary.CreateAsync();
        await sample.Bed.Library.PackageWriter.WriteAsync(LibraryPackageOptions.Default, Package, cancellationToken: Token);
    }

    public async ValueTask DisposeAsync()
    {
        await sample.DisposeAsync();
        output.Dispose();
        appData.Dispose();
    }

    [Fact]
    public async Task Open_CurrentFormat_ReadsTheFileInPlace()
    {
        var result = await Reader().OpenAsync(Package, Token);

        await using var package = Assert.IsAssignableFrom<IOpenedLibraryPackage>(result.Package);
        Assert.Null(result.Refusal);
        Assert.Equal(Path.GetFullPath(Package), package.ReadPath);
        Assert.Equal(package.OriginalPath, package.ReadPath);
        Assert.False(package.WasUpgraded);
        Assert.False(package.IsNewerMinor);
        Assert.Equal(LibraryPackageFormat.CurrentVersion, package.SourceFormat);
        Assert.Equal(LibraryPackageFormat.CurrentVersion, package.Manifest.FormatVersion);
    }

    [Fact]
    public async Task ReadSummary_GivesTheLibraryAndTheCounts()
    {
        await using var package = await OpenAsync();

        var summary = await package.ReadSummaryAsync(Token);

        Assert.Equal(sample.Bed.Library.Library.Name, summary.LibraryName);
        Assert.Equal(sample.SearchModel.Id.Value, summary.ActiveSearchModelId);
        Assert.Equal(PackageFile.Count(Package, T.Items), summary.ItemCount);
        Assert.Equal(2, summary.FolderCount);
        Assert.Equal(PackageFile.Count(Package, T.Collections), summary.CollectionCount);
        Assert.Equal(2, summary.SavedSearchCount);
        Assert.Equal(PackageFile.Count(Package, T.Embeddings), summary.EmbeddingCount);
    }

    [Fact]
    public async Task ReadFolders_GivesLabelsOnly()
    {
        await using var package = await OpenAsync();

        var folders = await package.ReadFoldersAsync(Token);

        Assert.Equal(new PackageFolder[] { new(sample.Photos.Id.Value, "Photos"), new(sample.Videos.Id.Value, "Videos") }, folders);
    }

    [Fact]
    public async Task ReadItems_GivesEveryItemsMatchKeys()
    {
        await using var package = await OpenAsync();

        var items = await package.ReadItemsAsync(Token).ToListAsync(Token);

        Assert.Equal(package.Manifest.ItemCount, items.Count);
        Assert.Equal(items.OrderBy(item => item.Id.ToByteArray(bigEndian: true), ByteOrder.Instance).Select(item => item.Id), items.Select(item => item.Id));
        var photo = Assert.Single(items, item => item.Id == sample.Photo.Id.Value);
        Assert.Equal(sample.Photos.Id.Value, photo.FolderId);
        Assert.Equal(sample.Photo.Path.Value, photo.RelativePath);
        Assert.Equal(sample.Photo.MediaType, photo.MediaType);
        Assert.Equal(sample.Photo.SizeBytes, photo.SizeBytes);
        Assert.Equal(sample.Photo.FileCreatedAt, photo.FileCreatedAt);
        Assert.Equal(sample.Photo.FileModifiedAt, photo.FileModifiedAt);
        Assert.Equal(sample.Photo.Hashes, photo.Hashes);
        var facts = photo.ToFileFacts()!;
        Assert.Equal(photo.FileName, facts.FileName);
        Assert.Equal(sample.Photo.Hashes, facts.Hashes);
        var video = Assert.Single(items, item => item.Id == sample.Video.Id.Value);
        Assert.Equal("clip.mp4", video.FileName);
        Assert.Equal(sample.Video.Hashes.Fingerprint, video.Hashes.Fingerprint);
        Assert.Null(video.Hashes.ContentHash);
    }

    [Fact]
    public async Task Open_NewerMinorFormat_OpensAndLeavesUnknownMediaTypesToTheCaller()
    {
        PackageFile.Execute(Package, $"""
            UPDATE {T.Manifest} SET value = '1.4' WHERE key = 'format_version';
            UPDATE {T.Items} SET media_type = 'Hologram' WHERE path = '2024/clip.mp4';
            """);

        await using var package = await OpenAsync();

        Assert.True(package.IsNewerMinor);
        Assert.False(package.WasUpgraded);
        var video = Assert.Single(await package.ReadItemsAsync(Token).ToListAsync(Token), item => item.Id == sample.Video.Id.Value);
        Assert.Null(video.MediaType);
        Assert.Null(video.ToFileFacts());
    }

    [Fact]
    public async Task Open_NewerMajorFormat_IsRefusedWithTheWritersVersion()
    {
        PackageFile.Execute(Package, $"UPDATE {T.Manifest} SET value = '2.1' WHERE key = 'format_version'");

        var result = await Reader(new ZeroToOne()).OpenAsync(Package, Token);

        Assert.Null(result.Package);
        Assert.Equal(LibraryPackageProblemKind.NewerFormat, result.Refusal!.Kind);
        Assert.Equal("2.1", result.Manifest!.FormatVersion.ToString());
        Assert.False(string.IsNullOrEmpty(result.Manifest.AppVersion));
        Assert.False(Directory.Exists(CopyFolder));
    }

    [Fact]
    public async Task Open_OlderMajorWithoutUpgradeSteps_IsNoLongerSupported()
    {
        PackageFile.Execute(Package, MakeFormat03);

        var result = await Reader().OpenAsync(Package, Token);

        Assert.Null(result.Package);
        Assert.Equal(LibraryPackageProblemKind.UnsupportedOlderFormat, result.Refusal!.Kind);
        Assert.Equal(new PackageFormatVersion(0, 3), result.Validation.FormatVersion);
    }

    [Fact]
    public async Task Open_OlderMajor_IsUpgradedOnACopyAndTheFileIsUnchanged()
    {
        PackageFile.Execute(Package, MakeFormat03);
        var before = await HashAsync(Package);
        var step = new ZeroToOne();

        var result = await Reader(step).OpenAsync(Package, Token);

        await using (var package = Assert.IsAssignableFrom<IOpenedLibraryPackage>(result.Package))
        {
            Assert.True(package.WasUpgraded);
            Assert.Equal(new PackageFormatVersion(0, 3), package.SourceFormat);
            Assert.Equal(new PackageFormatVersion(1, 0), package.Manifest.FormatVersion);
            Assert.Equal("windows", package.Manifest.AppPlatform);
            Assert.Equal(Path.GetFullPath(Package), package.OriginalPath);
            Assert.StartsWith(CopyFolder, package.ReadPath, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, step.Runs);
            Assert.Equal(PackageFile.Count(Package, T.Keyframes), PackageFile.Count(package.ReadPath, T.Keyframes, "keyframe_index >= 0"));
            Assert.Equal(package.Manifest.ItemCount, (await package.ReadItemsAsync(Token).ToListAsync(Token)).Count);
            Assert.Equal(before, await HashAsync(Package));

            await package.DisposeAsync();

            Assert.False(File.Exists(package.ReadPath));
            await Assert.ThrowsAsync<ObjectDisposedException>(() => package.ReadSummaryAsync(Token));
        }

        Assert.Empty(Directory.EnumerateFileSystemEntries(CopyFolder));
    }

    [Fact]
    public async Task Open_UpgradeStepFails_IsRefusedAsDamagedAndTheCopyIsDeleted()
    {
        PackageFile.Execute(Package, MakeFormat03);

        var result = await Reader(new ZeroToOne(sql: "ALTER TABLE no_such_table ADD COLUMN x INTEGER")).OpenAsync(Package, Token);

        Assert.Null(result.Package);
        Assert.Equal(LibraryPackageProblemKind.Damaged, result.Refusal!.Kind);
        Assert.Contains("0.3", result.Refusal.Detail, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(CopyFolder));
    }

    [Fact]
    public async Task Open_UpgradedCopyStillInvalid_IsRefusedWithTheCopysProblem()
    {
        PackageFile.Execute(Package, MakeFormat03 + $"DROP TABLE {T.TranscriptSegments};");

        var result = await Reader(new ZeroToOne()).OpenAsync(Package, Token);

        Assert.Null(result.Package);
        Assert.Equal(LibraryPackageProblemKind.MissingTable, result.Refusal!.Kind);
        Assert.Equal(new PackageFormatVersion(0, 3), result.Validation.FormatVersion);
        Assert.Empty(Directory.EnumerateFileSystemEntries(CopyFolder));
    }

    [Fact]
    public async Task Dispose_WhileReadingAnUpgradedCopy_DeletesTheCopyWhenTheReadEnds()
    {
        PackageFile.Execute(Package, MakeFormat03);
        var package = (await Reader(new ZeroToOne()).OpenAsync(Package, Token)).Package!;
        var items = package.ReadItemsAsync(Token).GetAsyncEnumerator(Token);
        Assert.True(await items.MoveNextAsync());

        await package.DisposeAsync();

        Assert.True(File.Exists(package.ReadPath));
        await items.DisposeAsync();
        Assert.False(File.Exists(package.ReadPath));
        Assert.Throws<ObjectDisposedException>(() => package.ReadItemsAsync(Token).GetAsyncEnumerator(Token).MoveNextAsync().AsTask().GetAwaiter().GetResult());
    }

    [Fact]
    public async Task Open_OlderPackageThatCantBeCopied_IsUnreadable()
    {
        PackageFile.Execute(Package, MakeFormat03);
        Directory.CreateDirectory(Path.GetDirectoryName(CopyFolder)!);
        await File.WriteAllTextAsync(CopyFolder, "a file where the copy folder should be", Token);

        var result = await Reader(new ZeroToOne()).OpenAsync(Package, Token);

        Assert.Null(result.Package);
        Assert.Equal(LibraryPackageProblemKind.Unreadable, result.Refusal!.Kind);
        Assert.Equal(new PackageFormatVersion(0, 3), result.Validation.FormatVersion);
    }

    [Fact]
    public async Task Open_CancelledWhileUpgrading_ThrowsAndLeavesNoCopy()
    {
        PackageFile.Execute(Package, MakeFormat03);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Reader(new ZeroToOne(during: cancel.Cancel)).OpenAsync(Package, cancel.Token));

        Assert.Empty(Directory.EnumerateFileSystemEntries(CopyFolder));
    }

    [Fact]
    public async Task Open_Upgrading_DeletesLeftoversButNotOpenCopies()
    {
        PackageFile.Execute(Package, MakeFormat03);
        var reader = Reader(new ZeroToOne());
        await using var first = (await reader.OpenAsync(Package, Token)).Package!;
        var leftover = Path.Combine(CopyFolder, "crashed" + LibraryPackageFormat.Extension);
        await File.WriteAllTextAsync(leftover, "left by a crash", Token);

        await using var second = (await reader.OpenAsync(Package, Token)).Package!;

        Assert.False(File.Exists(leftover));
        Assert.True(File.Exists(first.ReadPath));
        Assert.NotEqual(first.ReadPath, second.ReadPath);
    }

    [Fact]
    public async Task Open_TextFile_IsRefusedAsNotAPackage()
    {
        var path = output.Combine("notes.mfcpkg");
        await File.WriteAllTextAsync(path, "not a database at all, just some text that is long enough", Token);

        var result = await Reader().OpenAsync(path, Token);

        Assert.Equal(LibraryPackageProblemKind.NotAPackage, result.Refusal!.Kind);
    }

    [Fact]
    public void Create_StepNotBeforeTheCurrentMajor_Throws()
    {
        Assert.Throws<ArgumentException>(() => Reader(new ZeroToOne(fromMajor: LibraryPackageFormat.CurrentVersion.Major)));
        Assert.Throws<ArgumentException>(() => Reader(new ZeroToOne(), new ZeroToOne()));
    }

    private string CopyFolder => Path.Combine(appData.Path, "cache", LibraryPackageReader.CopyFolderName);

    private static async Task<string> HashAsync(string path) => Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path, Token)));

    private LibraryPackageReader Reader(params IPackageUpgradeStep[] steps)
    {
        var paths = new AppPaths(appData.Path);
        Assert.Equal(Path.Combine(appData.Path, "cache"), paths.CacheDirectory);
        return new LibraryPackageReader(new LibraryPackageValidator(), paths, NullLogger<LibraryPackageReader>.Instance, steps);
    }

    private async Task<IOpenedLibraryPackage> OpenAsync()
    {
        var result = await Reader().OpenAsync(Package, Token);
        return result.Package ?? throw new InvalidOperationException(result.Refusal!.Detail);
    }

    /// <summary>
    /// The synthetic 0→1 step: undoes <see cref="MakeFormat03"/>.
    /// </summary>
    private sealed class ZeroToOne(Action? during = null, string? sql = null, int fromMajor = 0) : IPackageUpgradeStep
    {
        public int Runs { get; private set; }

        public int FromMajor => fromMajor;

        public void Upgrade(SqliteConnection connection, SqliteTransaction transaction)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql ?? $"""
                ALTER TABLE {T.Keyframes} RENAME COLUMN idx TO keyframe_index;
                INSERT INTO {T.Manifest} (key, value) VALUES ('app_platform', 'windows');
                """;
            command.ExecuteNonQuery();
            during?.Invoke();
            Runs++;
        }
    }

    private sealed class ByteOrder : IComparer<byte[]>
    {
        public static ByteOrder Instance { get; } = new();

        public int Compare(byte[]? x, byte[]? y) => x.AsSpan().SequenceCompareTo(y);
    }
}
