using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Testing.Files;

namespace MediaFileClassifier.Infrastructure.Tests.TestSupport;

/// <summary>
/// Tests for the library template (MFC-1124, D742) and <see cref="TemporaryFolder.Delete"/>: copies are independent
/// libraries at the current schema, and many tests can start at once.
/// </summary>
public sealed class LibraryTemplateTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CreateAsync_FromTheTemplate_IsAnOpenLibraryAtTheCurrentSchema()
    {
        await using var bed = await LibraryTestBed.CreateAsync();

        Assert.Equal("test", bed.Library.Library.Name);
        Assert.Equal(Library.CurrentSchemaVersion, bed.Library.Library.SchemaVersion);
        Assert.Equal(LibraryTestBed.Start, bed.Library.Library.CreatedAt);
        Assert.Equal(0, await bed.Library.Items.CountAsync(Token));
    }

    [Fact]
    public async Task CreateAsync_TwoBeds_AreIndependentLibraries()
    {
        await using var first = await LibraryTestBed.CreateAsync();
        await using var second = await LibraryTestBed.CreateAsync();

        await first.Library.Items.AddAsync(first.NewItem(1), Token);

        Assert.NotEqual(first.Temporary.DatabasePath, second.Temporary.DatabasePath);
        Assert.Equal(1, await first.Library.Items.CountAsync(Token));
        Assert.Equal(0, await second.Library.Items.CountAsync(Token));
    }

    [Fact]
    public async Task CreateAsync_ManyAtOnce_AllGetTheirOwnLibrary()
    {
        var beds = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => LibraryTestBed.CreateAsync()));
        try
        {
            Assert.Equal(8, beds.Select(bed => bed.Temporary.DatabasePath).Distinct().Count());
        }
        finally
        {
            foreach (var bed in beds)
            {
                await bed.DisposeAsync();
            }
        }
    }

    [Fact]
    public void Delete_FolderTree_RemovesItAndToleratesAFolderThatIsGone()
    {
        using var temp = new TemporaryFolder();
        var tree = temp.Combine("a", "b");
        Directory.CreateDirectory(tree);
        File.WriteAllText(Path.Combine(tree, "file.txt"), "x");

        TemporaryFolder.Delete(temp.Combine("a"));
        TemporaryFolder.Delete(temp.Combine("a"));

        Assert.False(Directory.Exists(temp.Combine("a")));
    }
}
