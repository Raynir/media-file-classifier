using System.Text;
using System.Text.Json;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.FlatExport;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

public sealed class FlatExportWriterTests : IAsyncLifetime
{
    private readonly TemporaryFolder output = new();
    private SamplePackageLibrary sample = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => sample = await SamplePackageLibrary.CreateAsync();

    public async ValueTask DisposeAsync()
    {
        await sample.DisposeAsync();
        output.Dispose();
    }

    [Fact]
    public async Task Write_CsvOfTheSampleLibrary_HasABomAHeaderAndARowPerExportedItem()
    {
        var destination = output.Combine("sample.csv");

        var result = await WriteAsync(ExportFormat.Csv, LibraryPackageOptions.Default, destination);

        var bytes = await File.ReadAllBytesAsync(destination, Token);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        var lines = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(string.Join(',', FlatExportWriter.Columns), lines[0]);
        Assert.Equal(4, lines.Length);
        Assert.Equal(3, result.ItemCount);
        Assert.Equal(new FileInfo(destination).Length, result.SizeBytes);
        Assert.DoesNotContain(sample.ExcludedPhoto.Path.FileName, string.Join('\n', lines), StringComparison.Ordinal);
        Assert.Equal([Path.GetFileName(destination)], Directory.GetFiles(output.Path).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Write_CsvOfTheSampleLibrary_ShowsEffectiveValuesAndNoAbsolutePath()
    {
        var destination = output.Combine("sample.csv");

        await WriteAsync(ExportFormat.Csv, LibraryPackageOptions.Default, destination);

        var text = await File.ReadAllTextAsync(destination, Token);
        var photo = text.Split("\r\n").Single(line => line.Contains(sample.Photo.Path.Value, StringComparison.Ordinal));
        Assert.Contains("A dog", photo, StringComparison.Ordinal);
        Assert.DoesNotContain("A staged dog", text, StringComparison.Ordinal);
        Assert.DoesNotContain(sample.Photos.DisplayPath, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("grass", photo, StringComparison.Ordinal);
        Assert.Contains("pets", photo, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Write_JsonOfTheSampleLibrary_IsAnArrayWithAnObjectPerItem()
    {
        var destination = output.Combine("sample.json");

        await WriteAsync(ExportFormat.Json, LibraryPackageOptions.Default, destination);

        using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(destination, Token));
        var items = document.RootElement.EnumerateArray().ToList();
        Assert.Equal(3, items.Count);
        Assert.All(items, item => Assert.Equal(FlatExportWriter.Columns, item.EnumerateObject().Select(property => property.Name)));
        var photo = items.Single(item => item.GetProperty("relative_path").GetString() == sample.Photo.Path.Value);
        Assert.Equal("A dog", photo.GetProperty("description").GetString());
        Assert.Contains("dog", photo.GetProperty("objects").EnumerateArray().Select(entry => entry.GetString()));
        Assert.True(photo.GetProperty("favorite").GetBoolean());
        Assert.Equal(JsonValueKind.Array, photo.GetProperty("tags").ValueKind);
    }

    [Fact]
    public async Task Write_SelectionScope_HoldsOnlyTheChosenItems()
    {
        var destination = output.Combine("selection.json");
        var options = new LibraryPackageOptions(PackageScope.Selection, ItemIds: [sample.Photo.Id, sample.ExcludedPhoto.Id]);

        var result = await WriteAsync(ExportFormat.Json, options, destination);

        Assert.Equal(1, result.ItemCount);
        using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(destination, Token));
        Assert.Equal(sample.Photo.Path.Value, Assert.Single(document.RootElement.EnumerateArray()).GetProperty("relative_path").GetString());
    }

    [Fact]
    public async Task Write_FolderScope_HoldsOnlyTheFoldersItems()
    {
        var destination = output.Combine("folder.csv");
        var options = new LibraryPackageOptions(PackageScope.Folders, FolderIds: [sample.Videos.Id]);

        var result = await WriteAsync(ExportFormat.Csv, options, destination);

        Assert.Equal(1, result.ItemCount);
    }

    [Fact]
    public async Task Write_Cancelled_LeavesTheDestinationAndNoTemporaryFile()
    {
        var destination = output.Combine("keep.csv");
        await File.WriteAllTextAsync(destination, "old", Token);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => FlatExportWriter.WriteAsync(sample.Bed.Library, ExportFormat.Csv, LibraryPackageOptions.Default, destination, null, cancel.Token));

        Assert.Equal("old", await File.ReadAllTextAsync(destination, Token));
        Assert.Equal([destination], Directory.GetFiles(output.Path));
    }

    private Task<LibraryPackageResult> WriteAsync(ExportFormat format, LibraryPackageOptions options, string destination) =>
        FlatExportWriter.WriteAsync(sample.Bed.Library, format, options, destination, null, Token);
}
