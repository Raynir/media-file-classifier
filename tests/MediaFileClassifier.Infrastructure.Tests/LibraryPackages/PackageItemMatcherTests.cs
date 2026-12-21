using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Matching;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

/// <summary>
/// Tests for <see cref="PackageItemMatcher"/> on the import test set (E07-S09-T02 "Done when"): real writer, reader,
/// file matcher and libraries.
/// </summary>
public sealed class PackageItemMatcherTests : IAsyncLifetime
{
    private readonly PackageItemMatcher matcher = new(new FileMatcherFactory());
    private ImportTestSet set = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => set = await ImportTestSet.CreateAsync();

    public ValueTask DisposeAsync() => set.DisposeAsync();

    [Theory]
    [InlineData("Photos:album/same.jpg", PackageMatchKind.SameId, "same")]
    [InlineData("Photos:album/beach.jpg", PackageMatchKind.ContentHash, "beach")]
    [InlineData("Photos:album/fp.jpg", PackageMatchKind.Fingerprint, "fp")]
    [InlineData("Photos:album/dup.jpg", PackageMatchKind.ContentHash, "dup,dup-copy")]
    [InlineData("Photos:album/stray.jpg", PackageMatchKind.ContentHash, "stray")]
    [InlineData("Videos:2024/clip.mp4", PackageMatchKind.ContentHash, "clip")]
    [InlineData("Videos:2024/clip2.mp4", PackageMatchKind.ContentHash, "clip2")]
    public async Task Match_ExactMatches_MergeAutomaticallyIntoEachCandidate(string source, PackageMatchKind kind, string targets)
    {
        var result = await MatchAsync();

        var match = Find(result, source);
        Assert.Equal(PackageMatchOutcome.Matched, match.Outcome);
        Assert.Equal(kind, match.Kind);
        Assert.Equal(targets.Split(',').Select(name => set.TargetItems[name].Id), match.Candidates.Select(candidate => candidate.ItemId));
        Assert.All(match.Candidates, candidate => Assert.Null(candidate.Similarity));
        Assert.Null(match.Reason);
    }

    [Theory]
    [InlineData("Photos:album/look.jpg", PackageMatchKind.LookAlike, "look", "98")]
    [InlineData("Photos:album/multi.jpg", PackageMatchKind.LookAlike, "multi-near,multi-far", "96,92")]
    [InlineData("Photos:album/name.jpg", PackageMatchKind.NameAndMetadata, "name", "")]
    [InlineData("Photos:album/fall.jpg", PackageMatchKind.NameAndMetadata, "fall-live", "")]
    public async Task Match_LookAlikeAndNameMatches_NeedReview(string source, PackageMatchKind kind, string targets, string similarities)
    {
        var result = await MatchAsync();

        var match = Find(result, source);
        Assert.Equal(PackageMatchOutcome.NeedsReview, match.Outcome);
        Assert.Equal(kind, match.Kind);
        Assert.Equal(targets.Split(',').Select(name => set.TargetItems[name].Id), match.Candidates.Select(candidate => candidate.ItemId));
        Assert.Equal(
            similarities.Length == 0 ? match.Candidates.Select(_ => (int?)null) : similarities.Split(',').Select(text => (int?)int.Parse(text, System.Globalization.CultureInfo.InvariantCulture)),
            match.Candidates.Select(candidate => candidate.Similarity));
    }

    [Theory]
    [InlineData("Photos:album/gone.jpg", PackageUnmatchedReason.NotFound)]
    [InlineData("Photos:album/removed.jpg", PackageUnmatchedReason.NotFound)]
    [InlineData("Photos:album/sameid-removed.jpg", PackageUnmatchedReason.NotFound)]
    [InlineData("Docs:doc.jpg", PackageUnmatchedReason.NotFound)]
    [InlineData("Scans:scan.png", PackageUnmatchedReason.FolderNotInLibrary)]
    public async Task Match_NoLiveFile_IsUnmatchedWithItsReason(string source, PackageUnmatchedReason reason)
    {
        var result = await MatchAsync();

        var match = Find(result, source);
        Assert.Equal(PackageMatchOutcome.Unmatched, match.Outcome);
        Assert.Equal(PackageMatchKind.None, match.Kind);
        Assert.Empty(match.Candidates);
        Assert.Equal(reason, match.Reason);
    }

    [Fact]
    public async Task Match_UnknownMediaType_IsSkippedAndCounted()
    {
        var result = await MatchAsync();

        var match = Find(result, "Photos:album/holo.jpg");
        Assert.Null(match.Item.MediaType);
        Assert.Equal(PackageMatchOutcome.UnknownType, match.Outcome);
        Assert.Empty(match.Candidates);
        Assert.Equal(1, result.UnknownTypeCount);
    }

    [Fact]
    public async Task Match_TestSet_CountsEveryOutcomeAndKind()
    {
        var progress = new List<int>();

        var result = await MatchAsync(new SynchronousProgress(progress));

        Assert.Equal(17, result.Items.Count);
        Assert.Equal(set.SourceIds.Values.Order(), result.Items.Select(match => match.Item.Id));
        Assert.Equal(7, result.MatchedCount);
        Assert.Equal(4, result.NeedsReviewCount);
        Assert.Equal(5, result.UnmatchedCount);
        Assert.Equal(1, result.UnknownTypeCount);
        Assert.Equal(
            new Dictionary<PackageMatchKind, int>
            {
                [PackageMatchKind.SameId] = 1,
                [PackageMatchKind.ContentHash] = 5,
                [PackageMatchKind.Fingerprint] = 1,
                [PackageMatchKind.LookAlike] = 2,
                [PackageMatchKind.NameAndMetadata] = 2,
            },
            result.CountsByKind);
        Assert.Equal([17], progress);
    }

    [Fact]
    public async Task Match_TestSet_MapsFoldersByItemsThenName()
    {
        var result = await MatchAsync();

        var photos = Mapping(result, set.Source.Folder.Id.Value);
        Assert.Equal((set.TargetMedia.Id, PackageFolderMappingSource.Items, string.Empty, "Photos"), (photos.TargetFolderId, photos.Source, photos.StripPrefix, photos.AddPrefix));
        var videos = Mapping(result, set.SourceVideos.Id.Value);
        Assert.Equal((set.TargetClips.Id, PackageFolderMappingSource.Items, "2024", string.Empty), (videos.TargetFolderId, videos.Source, videos.StripPrefix, videos.AddPrefix));
        var docs = Mapping(result, set.SourceDocs.Id.Value);
        Assert.Equal((set.TargetDocs.Id, PackageFolderMappingSource.Name), (docs.TargetFolderId, docs.Source));
        var scans = Mapping(result, set.SourceScans.Id.Value);
        Assert.Equal((null, PackageFolderMappingSource.None), (scans.TargetFolderId, scans.Source));
        Assert.Equal(4, result.Folders.Folders.Count);
    }

    [Fact]
    public async Task Match_TestSet_MapsSavedSearchFolderFilters()
    {
        var result = await MatchAsync();
        var photos = set.Source.Folder.Id;
        var videos = set.SourceVideos.Id;
        var filter = new Abstractions.Search.Filters.FolderValue(
            [$"{photos}", $"{photos}/album", $"{videos}/2024/Trips", $"{videos}/2023", $"{set.SourceScans.Id}"],
            includeSubfolders: true);

        var mapped = result.Folders.Map(filter);

        Assert.Equal(2, mapped.Dropped);
        var value = Assert.IsType<Abstractions.Search.Filters.FolderValue>(mapped.Value);
        Assert.True(value.IncludeSubfolders);
        Assert.Equal(
            new[] { $"{set.TargetMedia.Id}/Photos", $"{set.TargetMedia.Id}/Photos/album", $"{set.TargetClips.Id}/Trips" }.Order(StringComparer.Ordinal),
            value.Folders);
    }

    [Fact]
    public async Task Match_IntoTheSourceLibrary_MatchesEveryItemByIdAndEveryFolderById()
    {
        await using var package = await set.OpenAsync();

        var result = await matcher.MatchAsync(set.Source.Library, package, cancellationToken: Token);

        Assert.All(
            result.Items.Where(match => match.Item.MediaType is not null),
            match => Assert.Equal((PackageMatchKind.SameId, match.Item.Id), (match.Kind, Assert.Single(match.Candidates).ItemId.Value)));
        Assert.All(result.Folders.Folders, mapping => Assert.Equal((PackageFolderMappingSource.SameId, mapping.Folder.Id), (mapping.Source, mapping.TargetFolderId!.Value.Value)));
    }

    [Fact]
    public async Task Match_MoreItemsThanABatch_ReportsProgressPerBatch()
    {
        var count = PackageItemMatcher.BatchSize + 20;
        await set.Source.Library.Items.AddRangeAsync([.. Enumerable.Range(1, count).Select(set.Source.NewItem)], Token);
        var path = set.PackagePath + ".big" + LibraryPackageFormat.Extension;
        await set.Source.Library.PackageWriter.WriteAsync(LibraryPackageOptions.Default, path, cancellationToken: Token);
        var opened = await set.Reader().OpenAsync(path, Token);
        await using var package = opened.Package!;
        var progress = new List<int>();

        var result = await matcher.MatchAsync(set.Source.Library, package, new SynchronousProgress(progress), Token);

        Assert.Equal(count + 17, result.Items.Count);
        Assert.Equal([PackageItemMatcher.BatchSize, count + 17], progress);
        Assert.Equal(count + 17, result.CountsByKind[PackageMatchKind.SameId]); // This package wasn't given the unknown type.
    }

    [Fact]
    public async Task Match_Cancelled_Throws()
    {
        await using var package = await set.OpenAsync();
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => matcher.MatchAsync(set.Target.Library, package, cancellationToken: cancel.Token));
    }

    [Theory]
    [InlineData("album/a.jpg", "album/a.jpg", "", "")]
    [InlineData("album/a.jpg", "Photos/album/a.jpg", "", "Photos")]
    [InlineData("2024/Trips/a.jpg", "Trips/a.jpg", "2024", "")]
    [InlineData("ALBUM/A.jpg", "x/album/a.JPG", "", "x")]
    public void Offset_PathsThatEndAlike_GiveThePrefixes(string package, string library, string strip, string add) =>
        Assert.Equal((strip, add), PackageItemMatcher.Offset(package, library));

    [Theory]
    [InlineData("album/a.jpg", "album/b.jpg")]
    [InlineData("one/a.jpg", "two/a.jpg")]
    public void Offset_PathsThatDiffer_GiveNone(string package, string library) =>
        Assert.Null(PackageItemMatcher.Offset(package, library));

    private static PackageItemMatch FindIn(PackageMatchResult result, Guid id) => Assert.Single(result.Items, match => match.Item.Id == id);

    private static PackageFolderMapping Mapping(PackageMatchResult result, Guid packageFolderId) =>
        result.Folders.Find(packageFolderId) ?? throw new InvalidOperationException("No mapping.");

    private PackageItemMatch Find(PackageMatchResult result, string source) => FindIn(result, set.SourceIds[source]);

    private async Task<PackageMatchResult> MatchAsync(IProgress<int>? progress = null)
    {
        await using var package = await set.OpenAsync();
        return await matcher.MatchAsync(set.Target.Library, package, progress, Token);
    }

    private sealed class SynchronousProgress(List<int> values) : IProgress<int>
    {
        public void Report(int value) => values.Add(value);
    }
}
