using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;
using MediaFileClassifier.Testing.Files;
using T = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.LibraryPackageFormat.Tables;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

public sealed class LibraryPackageWriterTests : IAsyncLifetime
{
    private readonly TemporaryFolder output = new();
    private SamplePackageLibrary sample = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Destination => output.Combine("sample" + LibraryPackageFormat.Extension);

    public async ValueTask InitializeAsync() => sample = await SamplePackageLibrary.CreateAsync();

    public async ValueTask DisposeAsync()
    {
        await sample.DisposeAsync();
        output.Dispose();
    }

    [Fact]
    public async Task Write_SampleLibrary_ProducesAPackageThatPassesValidation()
    {
        var result = await WriteAsync(LibraryPackageOptions.Default);

        var validation = await new LibraryPackageValidator().ValidateAsync(Destination, Token);
        Assert.True(validation.IsValid, string.Join("; ", validation.Problems));
        var manifest = validation.Manifest!;
        Assert.Equal(LibraryPackageFormat.CurrentVersion, manifest.FormatVersion);
        Assert.Equal(result.PackageId, manifest.PackageId);
        Assert.Equal(PackageScope.Library, manifest.Scope);
        Assert.Equal(sample.Bed.Library.Library.Id.Value, manifest.SourceLibraryId);
        Assert.Equal(sample.Bed.Library.Library.SchemaVersion, manifest.SourceSchemaVersion);
        Assert.Equal("windows", manifest.AppPlatform);
        Assert.Equal(LibraryTestBedStart, manifest.CreatedAt);
        Assert.Equal(3, manifest.ItemCount);
        Assert.Equal(3, result.ItemCount);
        Assert.Equal([sample.SearchModel.Id.Value], manifest.EmbeddingModels);
        Assert.Equal([sample.SearchModel.Id], result.EmbeddingModels);
        Assert.Equal(new FileInfo(Destination).Length, result.SizeBytes);
        Assert.Equal("delete", PackageFile.Scalar(Destination, "PRAGMA journal_mode"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CheckKeys_FailsOnlyWhenARowPointsAtAMissingRow(bool dangling)
    {
        // The writer doesn't enforce the keys while it writes (MFC-1190), so this check is what keeps a broken package from being finished.
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        connection.Open();
        Run(connection, null, "PRAGMA foreign_keys = OFF;");
        using var transaction = connection.BeginTransaction();
        Run(connection, transaction, "CREATE TABLE folders (id INTEGER PRIMARY KEY); CREATE TABLE items (id INTEGER PRIMARY KEY, folder_id INTEGER NOT NULL REFERENCES folders (id)); INSERT INTO folders VALUES (1); INSERT INTO items VALUES (1, 1);");
        if (dangling)
        {
            Run(connection, transaction, "INSERT INTO items VALUES (2, 7);");
        }

        if (dangling)
        {
            var failure = Assert.Throws<InvalidOperationException>(() => LibraryPackageWriter.CheckKeys(connection, transaction));
            Assert.Contains("items", failure.Message, StringComparison.Ordinal);
            Assert.Contains("folders", failure.Message, StringComparison.Ordinal);
        }
        else
        {
            LibraryPackageWriter.CheckKeys(connection, transaction);
        }
    }

    private static void Run(Microsoft.Data.Sqlite.SqliteConnection connection, Microsoft.Data.Sqlite.SqliteTransaction? transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // Constant SQL of this test.
        command.CommandText = sql;
#pragma warning restore CA2100
        command.ExecuteNonQuery();
    }

    [Fact]
    public async Task Write_SampleLibrary_HoldsEveryKindOfData()
    {
        await WriteAsync(LibraryPackageOptions.Default);

        Assert.Equal(sample.ExportedItems.Select(item => Hex(item.Id)).Order(), Column($"SELECT hex(id) FROM {T.Items}").Order());
        Assert.Equal(1, Count(T.TechnicalMetadata));
        Assert.Equal(1, Count(T.TechnicalFieldValues));
        Assert.Equal(2, Count(T.Keyframes));

        // Only the active, applied runs: not the old, the staged or the excluded item's.
        Assert.Equal(new[] { Hex(sample.ActiveCaption.Id), Hex(sample.TranscriptRun.Id) }.Order(), Column($"SELECT hex(id) FROM {T.AnalysisRuns}").Order());
        Assert.Equal(3, Count(T.AiFieldValues));
        Assert.Equal(2, Count(T.UserFieldValues));
        Assert.Equal(["canon", "dog", "grass", "pets"], Column($"SELECT tag FROM {T.TagAssignments}").Order());
        Assert.Equal(1, Count(T.TagRejections));
        Assert.Equal(1, Count(T.Transcripts));
        Assert.Equal(2, Count(T.TranscriptSegments));
        Assert.Equal(3, Count(T.Collections));
        Assert.Equal(2, Count(T.CollectionMemberships));
        Assert.Equal(2, Count(T.SavedSearches));
        Assert.Equal(3, Count(T.Embeddings, $"model_id = x'{Hex(sample.SearchModel.Id)}'"));
        Assert.Equal(3, Count(T.Embeddings));
        Assert.Equal(1, Count(T.Library, $"active_search_model_id = x'{Hex(sample.SearchModel.Id)}'"));
        Assert.Equal(2, Count(T.ModelRegistrations));
        Assert.Equal(["Photos", "Videos"], Column($"SELECT label FROM {T.Folders}").Order());
    }

    [Fact]
    public async Task Write_SampleLibrary_UsesThePackageEncodings()
    {
        await WriteAsync(LibraryPackageOptions.Default);

        var item = PackageFile.Rows(Destination, $"SELECT length(id), media_type, hex(content_hash), hex(perceptual_hash), review_status, review_outcome, is_favorite, file_created_at FROM {T.Items} WHERE id = x'{Hex(sample.Photo.Id)}'").Single();
        Assert.Equal([16L, "Image", "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFA", "F0F0000000000001", "Reviewed", "Edited", 1L, "2026-10-29T12:00:00.0000000+00:00"], item);
        var metadata = PackageFile.Rows(Destination, $"SELECT date_taken, date_taken_offset_minutes, orientation FROM {T.TechnicalMetadata}").Single();
        Assert.Equal(["2024-07-01T09:30:00.0000000", 180L, "Normal"], metadata);
        Assert.Equal(["[\"dog\",\"grass\"]"], Column($"SELECT value FROM {T.AiFieldValues} WHERE field = 'Objects' AND is_list = 1"));
        Assert.Equal(["Собака"], Column($"SELECT other_form FROM {T.AiFieldValues} WHERE field = 'Description'"));
        Assert.Equal([2500L], PackageFile.Rows(Destination, $"SELECT timestamp_ms FROM {T.Keyframes} WHERE keyframe_index = 1").Single());
        var vector = (byte[])PackageFile.Scalar(Destination, $"SELECT vector FROM {T.Embeddings} WHERE item_id = x'{Hex(sample.Photo.Id)}'")!;
        Assert.Equal(8, vector.Length);
    }

    [Fact]
    public async Task Write_SampleLibrary_DropsRunReferencesThatStayHome()
    {
        await WriteAsync(LibraryPackageOptions.Default);

        // The notes' suggestion run is the old run, which isn't in the package; the title's is the active one.
        Assert.Equal([null], PackageFile.Rows(Destination, $"SELECT suggestion_run_id FROM {T.UserFieldValues} WHERE field = 'Notes'").Single());
        Assert.Equal(1, Count(T.UserFieldValues, $"field = 'Title' AND suggestion_run_id = x'{Hex(sample.ActiveCaption.Id)}'"));

        // The cover item is in the package; the cover file never is.
        Assert.Equal(1, Count(T.Collections, $"id = x'{Hex(sample.Summer.Id)}' AND cover_item_id = x'{Hex(sample.Photo.Id)}'"));
        Assert.Equal(0, Count(T.CollectionMemberships, $"item_id = x'{Hex(sample.ExcludedPhoto.Id)}'"));
    }

    [Fact]
    public async Task Write_SampleLibrary_LeaksNoAbsolutePathsOrDeviceSettings()
    {
        await WriteAsync(LibraryPackageOptions.Default);

        var texts = PackageFile.AllText(Destination);
        Assert.DoesNotContain(texts, text => RawMetadataScrubber.ContainsAbsolutePath(text.Text));
        Assert.DoesNotContain(texts, text => text.Text.Contains("Photos", StringComparison.Ordinal) && text.Where != "folders.label");
        Assert.DoesNotContain(texts, text => text.Text.Contains("nas", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(texts, text => text.Text.Contains("cover-cinema", StringComparison.Ordinal));
        Assert.DoesNotContain(texts, text => text.Text.Contains(nameof(LibrarySettings.AnalyzeAutomatically), StringComparison.Ordinal));
        var raw = (string)PackageFile.Scalar(Destination, $"SELECT raw_metadata_json FROM {T.TechnicalMetadata}")!;
        Assert.Equal("""{"Make":"Canon","Exposure":"1/250","Nested":{},"List":["ok"]}""", raw);
        Assert.Equal(["query.jpg"], Column($"SELECT image_name FROM {T.SavedSearches} WHERE image_name IS NOT NULL"));
    }

    [Fact]
    public async Task Write_Folders_HoldsOnlyThoseFoldersItemsAndWhatTheyReferTo()
    {
        var result = await WriteAsync(new LibraryPackageOptions(PackageScope.Folders, FolderIds: [sample.Videos.Id]));

        Assert.Equal(1, result.ItemCount);
        Assert.Equal([Hex(sample.Video.Id)], Column($"SELECT hex(id) FROM {T.Items}"));
        Assert.Equal(["Videos"], Column($"SELECT label FROM {T.Folders}"));
        Assert.Equal(["Cinema"], Column($"SELECT name FROM {T.Collections}"));
        Assert.Equal([Hex(sample.TranscriptRun.Id)], Column($"SELECT hex(id) FROM {T.AnalysisRuns}"));
        Assert.Equal(2, Count(T.SavedSearches));
        Assert.Equal("folders", PackageFile.Scalar(Destination, $"SELECT value FROM {T.Manifest} WHERE key = 'scope'"));
        Assert.True((await new LibraryPackageValidator().ValidateAsync(Destination, Token)).IsValid);
    }

    [Fact]
    public async Task Write_Selection_HoldsTheChosenItemsSkipsExcludedOnesAndKeepsParentCollections()
    {
        var result = await WriteAsync(new LibraryPackageOptions(PackageScope.Selection, ItemIds: [sample.Photo.Id, sample.ExcludedPhoto.Id, Id<MediaItem>.New()]));

        Assert.Equal(1, result.ItemCount);
        Assert.Equal([Hex(sample.Photo.Id)], Column($"SELECT hex(id) FROM {T.Items}"));
        Assert.Equal(["Photos"], Column($"SELECT label FROM {T.Folders}"));
        Assert.Equal(["Summer", "Trips"], Column($"SELECT name FROM {T.Collections}").Order());
        Assert.Equal("selection", PackageFile.Scalar(Destination, $"SELECT value FROM {T.Manifest} WHERE key = 'scope'"));
        Assert.True((await new LibraryPackageValidator().ValidateAsync(Destination, Token)).IsValid);
    }

    [Theory]
    [InlineData(PackageEmbeddings.None, 0, 0)]
    [InlineData(PackageEmbeddings.ActiveModel, 3, 1)]
    [InlineData(PackageEmbeddings.AllModels, 4, 2)]
    public async Task Write_Embeddings_FollowsTheOption(PackageEmbeddings embeddings, int rows, int models)
    {
        var result = await WriteAsync(new LibraryPackageOptions(PackageScope.Library, embeddings));

        Assert.Equal(rows, Count(T.Embeddings));
        Assert.Equal(models, result.EmbeddingModels.Count);
        Assert.True((await new LibraryPackageValidator().ValidateAsync(Destination, Token)).IsValid);
    }

    [Fact]
    public async Task Write_Cancelled_LeavesTheDestinationAsItWasAndNoTempFile()
    {
        await File.WriteAllTextAsync(Destination, "old", Token);
        using var cancel = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => sample.Bed.Library.PackageWriter.WriteAsync(LibraryPackageOptions.Default, Destination, new CancelOnReport(cancel), cancel.Token));

        Assert.Equal("old", await File.ReadAllTextAsync(Destination, Token));
        Assert.Equal([Destination], Directory.GetFiles(output.Path));
    }

    [Fact]
    public async Task Write_ExistingFile_IsReplacedAndStaleTempFilesOfThatDestinationGo()
    {
        await File.WriteAllTextAsync(Destination, "old", Token);
        var stale = LibraryPackageWriter.TempPath(Destination, Guid.NewGuid());
        var notOurs = output.Combine(".sample.mfcpkg.notes.tmp");
        await File.WriteAllTextAsync(stale, "partial", Token);
        await File.WriteAllTextAsync(notOurs, "keep", Token);

        await WriteAsync(LibraryPackageOptions.Default);

        Assert.True((await new LibraryPackageValidator().ValidateAsync(Destination, Token)).IsValid);
        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(notOurs));
    }

    [Fact]
    public async Task Write_ReportsProgressPerPageUpToTheItemCount()
    {
        var progress = new RecordingProgress();

        await sample.Bed.Library.PackageWriter.WriteAsync(LibraryPackageOptions.Default, Destination, progress, Token);

        Assert.Equal([new LibraryPackageProgress(0, 3), new LibraryPackageProgress(3, 3)], progress.Reports);
    }

    [Fact]
    public async Task Write_MissingDestinationFolder_Throws()
    {
        var destination = output.Combine("missing", "a" + LibraryPackageFormat.Extension);

        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => sample.Bed.Library.PackageWriter.WriteAsync(LibraryPackageOptions.Default, destination, cancellationToken: Token));
    }

    [Theory]
    [InlineData(@"D:\Photos", null, "Photos")]
    [InlineData(@"D:\Photos\2024\", null, "2024")]
    [InlineData(@"D:\", "Holiday disk", "Holiday disk")]
    [InlineData(@"E:\", null, "E")]
    [InlineData("/storage/emulated/0/DCIM", null, "DCIM")]
    [InlineData(@"\\nas\share", null, "share")]
    public void Label_IsTheLastSegmentOrTheDrive(string displayPath, string? volumeLabel, string expected)
    {
        var folder = new IndexedFolder(
            Id<IndexedFolder>.New(),
            Id<Library>.New(),
            displayPath,
            displayPath,
            new FolderRules(),
            FolderStatus.Online,
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch,
            volumeLabel: volumeLabel);

        Assert.Equal(expected, LibraryPackageWriter.Label(folder));
    }

    private static DateTimeOffset LibraryTestBedStart => DataAccess.LibraryTestBed.Start;

    private static string Hex<TEntity>(Id<TEntity> id) => id.Value.ToString("N").ToUpperInvariant();

    private Task<LibraryPackageResult> WriteAsync(LibraryPackageOptions options) =>
        sample.Bed.Library.PackageWriter.WriteAsync(options, Destination, cancellationToken: Token);

    private long Count(string table, string where = "1 = 1") => PackageFile.Count(Destination, table, where);

    private List<string> Column(string sql) => [.. PackageFile.Rows(Destination, sql).Select(row => (string)row[0]!)];

    private sealed class CancelOnReport(CancellationTokenSource cancel) : IProgress<LibraryPackageProgress>
    {
        public void Report(LibraryPackageProgress value) => cancel.Cancel();
    }

    private sealed class RecordingProgress : IProgress<LibraryPackageProgress>
    {
        public List<LibraryPackageProgress> Reports { get; } = [];

        public void Report(LibraryPackageProgress value) => Reports.Add(value);
    }
}
