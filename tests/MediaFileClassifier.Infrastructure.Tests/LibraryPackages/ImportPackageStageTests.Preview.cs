using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Tests.Search;
using MediaFileClassifier.Testing.AI;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPreview;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

/// <summary>
/// Tests for <see cref="GetImportPreviewQueryHandler"/> on the import test set.
/// </summary>
public sealed partial class ImportPackageStageTests
{
    [Fact]
    public async Task Preview_RealPackage_SaysWhatItHoldsAndWhatTheImportNeeds()
    {
        var before = await File.ReadAllBytesAsync(set.PackagePath, Token);

        var preview = await PreviewAsync(set.PackagePath);

        var summary = preview.Summary!;
        Assert.Null(preview.Refusal);
        Assert.Equal(17, summary.Package.ItemCount);
        Assert.Equal(set.Source.Library.Library.Name, summary.Package.LibraryName);
        Assert.Equal(Library.Library.Name, summary.LibraryName);
        Assert.Equal(await Library.Items.CountAsync(MediaItemFilter.All, Token), summary.LibraryItemCount);
        Assert.False(summary.WasUpgraded);
        Assert.False(summary.IsNewerMinor);
        Assert.Equal(Layout.BackupsDirectory, summary.BackupsDirectory);
        Assert.InRange(summary.BackupBytes, 1, new FileInfo(Layout.DatabasePath).Length);
        Assert.Equal(before, await File.ReadAllBytesAsync(set.PackagePath, Token));
    }

    [Fact]
    public async Task Preview_PackageOfTheOpenLibrary_SaysSoAndNamesTheModelsThatAreNotInstalled()
    {
        var path = set.PackagePath + ".own";
        await Library.PackageWriter.WriteAsync(LibraryPackageOptions.Default, path, cancellationToken: Token);

        var summary = (await PreviewAsync(path)).Summary!;

        Assert.True(summary.SameLibrary);
        Assert.Equal(summary.Package.EmbeddingModels, summary.MissingModels);
    }

    [Fact]
    public async Task Preview_PackageOfAnotherLibrary_IsNotTheSame()
    {
        var path = set.PackagePath + ".other";
        await Library.PackageWriter.WriteAsync(LibraryPackageOptions.Default, path, cancellationToken: Token);
        await using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            await connection.OpenAsync(Token);
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE manifest SET value = '0191f0a0-0000-7000-8000-000000000001' WHERE key = 'source_library_id';";
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Token));
        }

        Assert.False((await PreviewAsync(path)).Summary!.SameLibrary);
    }

    [Fact]
    public async Task Preview_InstalledModel_IsNotMissing()
    {
        providers.Add(new FakeEmbeddingProvider());
        availability.Installed = true;
        var path = set.PackagePath;

        var summary = (await PreviewAsync(path)).Summary!;

        Assert.DoesNotContain(summary.MissingModels, model => model.ModelName == providers[0].Model.ModelName);
    }

    [Theory]
    [InlineData("not a database", LibraryPackageProblemKind.NotAPackage)]
    [InlineData(null, LibraryPackageProblemKind.Unreadable)]
    public async Task Preview_UnusableFile_IsRefused(string? content, LibraryPackageProblemKind kind)
    {
        var path = set.PackagePath + ".bad";
        if (content is not null)
        {
            await File.WriteAllTextAsync(path, content, Token);
        }

        var preview = await PreviewAsync(path);

        Assert.Null(preview.Summary);
        Assert.Equal(kind, preview.Refusal!.Kind);
    }

    private Task<ImportPreview> PreviewAsync(string path) =>
        new GetImportPreviewQueryHandler(new TestSession(Library), set.Reader(), CreateSupport(), NullLogger<GetImportPreviewQueryHandler>.Instance)
            .Handle(new GetImportPreviewQuery(path), Token);
}
