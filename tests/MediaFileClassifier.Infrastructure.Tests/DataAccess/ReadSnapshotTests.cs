using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// Tests that reads of several queries (<see cref="ReadSnapshot"/>) go on while a write such as a package merge runs.
/// </summary>
public sealed class ReadSnapshotTests : IAsyncLifetime
{
    private LibraryTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await LibraryTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Theory]
    [InlineData("activity")]
    [InlineData("transcript")]
    [InlineData("search")]
    [InlineData("export")]
    public async Task Read_WhileAnotherConnectionWrites_DoesNotWait_AndSeesTheStateBefore(string read)
    {
        var item = bed.NewItem(0);
        await bed.Library.Items.AddRangeAsync([item], Token);
        await using var db = await new LibraryConnectionFactory(bed.Library.Layout.DatabasePath).CreateContextAsync(cancellationToken: Token);
        await using var write = await db.Database.BeginTransactionAsync(Token);
        await db.MediaItems.ExecuteDeleteAsync(Token);

        // A read that needed the write lock would throw "database is locked" here.
        await Task.Run(() => ReadAsync(read, bed.Library, item.Id), Token);
    }

    private async Task ReadAsync(string read, IOpenLibrary library, Id<MediaItem> itemId)
    {
        switch (read)
        {
            case "activity":
                Assert.Equal(0, (await library.Activity.GetPageWithTotalAsync(ActivityFilter.All, 0, 10, Token)).Total);
                break;
            case "transcript":
                Assert.Null(await library.Transcripts.GetAsync(itemId, Token));
                break;
            case "search":
                Assert.Equal(1, (await library.Search.ListAsync(SearchFilter.None, default, false, 0, 10, cancellationToken: Token)).TotalCount);
                break;
            default:
                var result = await library.PackageWriter.WriteAsync(LibraryPackageOptions.Default, Path.Combine(library.Layout.RootDirectory, "test.mfcpkg"), cancellationToken: Token);
                Assert.Equal(1, result.ItemCount);
                break;
        }
    }
}
