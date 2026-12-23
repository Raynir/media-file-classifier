using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;
using MediaFileClassifier.Infrastructure.Paths;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Testing.Files;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using T = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.LibraryPackageFormat.Tables;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

/// <summary>
/// The import test set (E07-S09-T02): a source library written to a package by the real writer, and a target library
/// with a file for each match tier, duplicates, renamed and moved files, removed items and missing files. Hashes are
/// synthetic, so the set is deterministic and needs no media files.
/// </summary>
/// <remarks>
/// Source folders: <c>D:\Photos</c> (the bed's), <c>D:\Archive\Videos</c>, <c>D:\Old\Scans</c> and <c>D:\Docs</c>.
/// Target folders: the bed's <c>D:\Photos</c>, <c>E:\Media</c> (holds the photos under <c>Photos/</c>),
/// <c>E:\Clips</c> (is the videos' <c>2024</c> subfolder) and <c>G:\Backup\Docs</c>.
/// </remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Test SQL from constants.")]
internal sealed class ImportTestSet : IAsyncDisposable
{
    /// <summary>
    /// The perceptual hash of the look-alike item; far from <see cref="MultiHash"/>.
    /// </summary>
    public const ulong LookHash = 0x0F0F_0F0F_0F0F_0F0F;

    /// <summary>
    /// The perceptual hash of the item with two look-alikes.
    /// </summary>
    public const ulong MultiHash = 0xF0F0_F0F0_F0F0_F0F0;

    private static readonly DateTimeOffset Created = LibraryTestBed.Start.AddYears(-2);

    private readonly TemporaryFolder output = new();
    private readonly TemporaryFolder appData = new();

    private ImportTestSet(LibraryTestBed source, LibraryTestBed target)
    {
        Source = source;
        Target = target;
    }

    public LibraryTestBed Source { get; }

    public LibraryTestBed Target { get; }

    public string PackagePath => output.Combine("import-set" + LibraryPackageFormat.Extension);

    public IndexedFolder SourceVideos { get; private set; } = null!;

    public IndexedFolder SourceScans { get; private set; } = null!;

    public IndexedFolder SourceDocs { get; private set; } = null!;

    public IndexedFolder TargetMedia { get; private set; } = null!;

    public IndexedFolder TargetClips { get; private set; } = null!;

    public IndexedFolder TargetDocs { get; private set; } = null!;

    /// <summary>
    /// Gets the target items, by a short name used in the tests.
    /// </summary>
    public Dictionary<string, MediaItem> TargetItems { get; } = [];

    /// <summary>
    /// Gets the package items' IDs by their source path (<c>Folder:path</c>).
    /// </summary>
    public Dictionary<string, Guid> SourceIds { get; } = [];

    public static async Task<ImportTestSet> CreateAsync()
    {
        var set = new ImportTestSet(await LibraryTestBed.CreateAsync(), await LibraryTestBed.CreateAsync());
        await set.BuildAsync();
        return set;
    }

    public LibraryPackageReader Reader() =>
        new(new LibraryPackageValidator(), new AppPaths(appData.Path), NullLogger<LibraryPackageReader>.Instance, []);

    public async Task<IOpenedLibraryPackage> OpenAsync()
    {
        var result = await Reader().OpenAsync(PackagePath, TestContext.Current.CancellationToken);
        return result.Package ?? throw new InvalidOperationException(result.Refusal!.Detail);
    }

    public async ValueTask DisposeAsync()
    {
        await Source.DisposeAsync();
        await Target.DisposeAsync();
        output.Dispose();
        appData.Dispose();
    }

    internal static MediaItem Item(
        Id<IndexedFolder> folder,
        string path,
        long size,
        UInt128? fingerprint = null,
        UInt128? content = null,
        ulong? perceptual = null,
        MediaType type = MediaType.Image,
        Id<MediaItem>? id = null,
        bool excluded = false) =>
        new(
            id ?? Id<MediaItem>.New(),
            folder,
            RelativePath.From(path),
            type,
            size,
            Created,
            Created.AddDays(size % 97),
            LibraryTestBed.Start,
            new FileHashes { Fingerprint = fingerprint, ContentHash = content, PerceptualHash = perceptual },
            excluded ? MediaItemStatus.Excluded : MediaItemStatus.Indexed,
            excluded ? "Removed by the user" : null,
            LibraryTestBed.Start,
            ReviewStatus.Unreviewed,
            null,
            false,
            null);

    private async Task BuildAsync()
    {
        var token = TestContext.Current.CancellationToken;

        // Source library.
        var library = Source.Library.Library.Id;
        SourceVideos = IndexedFolder.Create(library, @"D:\Archive\Videos", @"D:\Archive\Videos", LibraryTestBed.Start);
        SourceScans = IndexedFolder.Create(library, @"D:\Old\Scans", @"D:\Old\Scans", LibraryTestBed.Start);
        SourceDocs = IndexedFolder.Create(library, @"D:\Docs", @"D:\Docs", LibraryTestBed.Start);
        foreach (var folder in new[] { SourceVideos, SourceScans, SourceDocs })
        {
            await Source.Library.Folders.AddAsync(folder, token);
        }

        var sameId = Id<MediaItem>.New();
        var removedSameId = Id<MediaItem>.New();
        var photos = Source.Folder.Id;
        var source = new List<(string Folder, MediaItem Item)>
        {
            ("Photos", Item(photos, "album/same.jpg", 1001, content: 1, id: sameId)),
            ("Photos", Item(photos, "album/beach.jpg", 1002, fingerprint: 102, content: 2)),
            ("Photos", Item(photos, "album/fp.jpg", 1003, fingerprint: 103)),
            ("Photos", Item(photos, "album/dup.jpg", 1004, content: 4)),
            ("Photos", Item(photos, "album/look.jpg", 1005, content: 5, perceptual: LookHash)),
            ("Photos", Item(photos, "album/multi.jpg", 1006, content: 6, perceptual: MultiHash)),
            ("Photos", Item(photos, "album/name.jpg", 1007, content: 7)),
            ("Photos", Item(photos, "album/gone.jpg", 1008, content: 8)),
            ("Photos", Item(photos, "album/removed.jpg", 1009, content: 9)),
            ("Photos", Item(photos, "album/fall.jpg", 1010, content: 10)),
            ("Photos", Item(photos, "album/sameid-removed.jpg", 1011, content: 11, id: removedSameId)),
            ("Photos", Item(photos, "album/holo.jpg", 1012, content: 12)),
            ("Photos", Item(photos, "album/stray.jpg", 1013, content: 13)),
            ("Videos", Item(SourceVideos.Id, "2024/clip.mp4", 2001, content: 21, type: MediaType.Video)),
            ("Videos", Item(SourceVideos.Id, "2024/clip2.mp4", 2002, content: 22, type: MediaType.Video)),
            ("Scans", Item(SourceScans.Id, "scan.png", 3001, content: 31)),
            ("Docs", Item(SourceDocs.Id, "doc.jpg", 4001, content: 41)),
        };
        await Source.Library.Items.AddRangeAsync([.. source.Select(entry => entry.Item)], token);
        foreach (var (folder, item) in source)
        {
            SourceIds[$"{folder}:{item.Path.Value}"] = item.Id.Value;
        }

        await Source.Library.PackageWriter.WriteAsync(LibraryPackageOptions.Default, PackagePath, cancellationToken: token);

        // A media type of a newer minor format (D075).
        await using (var connection = new SqliteConnection($"Data Source={PackagePath};Pooling=False"))
        {
            await connection.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = $"UPDATE {T.Items} SET media_type = 'Hologram' WHERE path = 'album/holo.jpg'";
            Assert.Equal(1, await command.ExecuteNonQueryAsync(token));
        }

        // Target library.
        library = Target.Library.Library.Id;
        TargetMedia = IndexedFolder.Create(library, @"E:\Media", @"E:\Media", LibraryTestBed.Start);
        TargetClips = IndexedFolder.Create(library, @"E:\Clips", @"E:\Clips", LibraryTestBed.Start);
        TargetDocs = IndexedFolder.Create(library, @"G:\Backup\Docs", @"G:\Backup\Docs", LibraryTestBed.Start);
        foreach (var folder in new[] { TargetMedia, TargetClips, TargetDocs })
        {
            await Target.Library.Folders.AddAsync(folder, token);
        }

        var media = TargetMedia.Id;
        TargetItems["same"] = Item(media, "Photos/album/renamed-same.jpg", 1001, content: 1001, id: sameId);
        TargetItems["beach"] = Item(media, "Photos/album/beach.jpg", 1002, fingerprint: 102, content: 2);
        TargetItems["fp"] = Item(media, "Photos/album/fp.jpg", 1003, fingerprint: 103, content: 1003);
        TargetItems["dup"] = Item(media, "Photos/album/dup.jpg", 1004, content: 4);
        TargetItems["dup-copy"] = Item(media, "Photos/copies/dup (1).jpg", 1004, content: 4);
        TargetItems["look"] = Item(media, "Photos/album/look-small.jpg", 500, content: 1005, perceptual: LookHash ^ 0b1);
        TargetItems["multi-near"] = Item(media, "Photos/album/multi-a.jpg", 600, content: 1006, perceptual: MultiHash ^ 0b11);
        TargetItems["multi-far"] = Item(media, "Photos/album/multi-b.jpg", 601, content: 1106, perceptual: MultiHash ^ 0b1_1111);
        TargetItems["name"] = Item(media, "Other/name.jpg", 1007, content: 1007);
        TargetItems["removed"] = Item(media, "Photos/album/removed.jpg", 1009, content: 9, excluded: true);
        TargetItems["fall-removed"] = Item(media, "Photos/album/fall.jpg", 1010, content: 10, excluded: true);
        TargetItems["fall-live"] = Item(media, "Elsewhere/fall.jpg", 1010, content: 1010);
        TargetItems["sameid-removed"] = Item(media, "Photos/album/sameid-removed.jpg", 1011, content: 1011, id: removedSameId, excluded: true);
        TargetItems["stray"] = Item(Target.Folder.Id, "stray.jpg", 1013, content: 13);
        TargetItems["clip"] = Item(TargetClips.Id, "clip.mp4", 2001, content: 21, type: MediaType.Video);
        TargetItems["clip2"] = Item(TargetClips.Id, "clip2.mp4", 2002, content: 22, type: MediaType.Video);
        await Target.Library.Items.AddRangeAsync([.. TargetItems.Values], token);
    }
}
