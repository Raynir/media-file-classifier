using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ExportOptions;
using MediaFileClassifier.UseCases.Tests.Libraries;

namespace MediaFileClassifier.UseCases.Tests.LibraryPackages;

/// <summary>
/// Tests for what the export dialog reads and estimates (E07-S08-T02).
/// </summary>
public sealed class ExportOptionsTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Handle_WithoutALibrary_ReturnsNullAndNoRows()
    {
        var session = new FakeLibrarySession();

        Assert.Null(await new GetExportOptionsQueryHandler(session).Handle(new GetExportOptionsQuery(), Token));
        Assert.Empty(await new GetExportEmbeddingsQueryHandler(session).Handle(new GetExportEmbeddingsQuery(PackageScope.Library), Token));
    }

    [Fact]
    public void Build_CountsFoldersWithoutExcludedItems_MarksOfflineOnes_AndSortsByLabel()
    {
        var library = Library.Create("Photos", Now);
        var trips = IndexedFolder.Create(library.Id, @"D:\Pictures\Trips", "h1", Now);
        var old = IndexedFolder.Create(library.Id, @"E:\Archive\", "h2", Now);
        old.MarkOffline(Now);

        var info = GetExportOptionsQueryHandler.Build(
            "Photos",
            [trips, old],
            [
                new FolderItemCount(trips.Id, MediaItemStatus.Indexed, 5),
                new FolderItemCount(trips.Id, MediaItemStatus.Excluded, 2),
                new FolderItemCount(old.Id, MediaItemStatus.Missing, 3),
            ],
            [],
            [],
            null,
            4,
            2);

        Assert.Equal(["Archive", "Trips"], info.Folders.Select(folder => folder.Label));
        Assert.Equal([3, 5], info.Folders.Select(folder => folder.ItemCount));
        Assert.Equal([true, false], info.Folders.Select(folder => folder.IsOffline));
        Assert.Equal(8, info.ItemCount);
        Assert.Equal(3, info.OfflineItemCount);
        Assert.Equal((4, 2), (info.CollectionCount, info.SavedSearchCount));
    }

    [Fact]
    public void Build_ListsModelsWithRows_ActiveFirst_AndSkipsEmptyOnes()
    {
        var clip = ModelRegistration.Create("local", "CLIP ViT-B/32", "1", null, 512, Now);
        var siglip = ModelRegistration.Create("local", "SigLIP", "1", null, 768, Now);
        var unused = ModelRegistration.Create("local", "Unused", "1", null, 4, Now);

        var info = GetExportOptionsQueryHandler.Build(
            "Photos",
            [],
            [],
            [clip, siglip, unused],
            [new EmbeddingModelRows(siglip.Id, 10, 768), new EmbeddingModelRows(clip.Id, 20, 512), new EmbeddingModelRows(unused.Id, 0, 4)],
            clip.Id,
            0,
            0);

        Assert.Equal([("CLIP ViT-B/32", true, 20), ("SigLIP", false, 10)], info.Models.Select(model => (model.Name, model.IsActive, model.Rows)));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void Build_WithoutAnActiveModel_TheOnlyModelWithEmbeddingsIsActive(int modelsWithRows, bool active)
    {
        var first = ModelRegistration.Create("local", "First", "1", null, 4, Now);
        var second = ModelRegistration.Create("local", "Second", "1", null, 4, Now);
        EmbeddingModelRows[] rows = [new(first.Id, 5, 4), new(second.Id, modelsWithRows == 2 ? 5 : 0, 4)];

        var info = GetExportOptionsQueryHandler.Build("Photos", [], [], [first, second], rows, null, 0, 0);

        Assert.Equal(active, info.Models.Any(model => model.IsActive));
    }

    [Theory]
    [InlineData(10, 512, 10 * ((512 * 2) + 12))]
    [InlineData(0, 512, 0)]
    public void Embeddings_IsRowsTimesDimensionTimesTwoPlusOverhead(int rows, int dimension, long expected)
    {
        Assert.Equal(expected, ExportSizeEstimate.Embeddings(new EmbeddingModelRows(Id<ModelRegistration>.New(), rows, dimension)));
    }

    [Fact]
    public void Total_PackageAddsItemsAndEmbeddings_FlatFilesIgnoreEmbeddings()
    {
        Assert.Equal(ExportSizeEstimate.PackageBaseBytes + (100 * ExportSizeEstimate.PackageBytesPerItem) + 5000, ExportSizeEstimate.Total(ExportFormat.Package, 100, 5000));
        Assert.Equal(100 * ExportSizeEstimate.FlatBytesPerItem, ExportSizeEstimate.Total(ExportFormat.Csv, 100, 5000));
        Assert.Equal(100 * ExportSizeEstimate.FlatBytesPerItem, ExportSizeEstimate.Total(ExportFormat.Json, 100, 5000));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(99, 99)]
    [InlineData(1_234_567, 1_200_000)]
    [InlineData(1_150_000_000, 1_200_000_000)]
    public void Round_KeepsTwoSignificantFigures(long bytes, long expected) => Assert.Equal(expected, ExportSizeEstimate.Round(bytes));
}
