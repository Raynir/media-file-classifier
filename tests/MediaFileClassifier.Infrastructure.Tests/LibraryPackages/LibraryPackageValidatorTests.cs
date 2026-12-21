using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;
using MediaFileClassifier.Testing.Files;
using T = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.LibraryPackageFormat.Tables;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

public sealed class LibraryPackageValidatorTests : IAsyncLifetime
{
    private readonly TemporaryFolder output = new();
    private readonly LibraryPackageValidator validator = new();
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
    }

    [Fact]
    public async Task Validate_TextFile_IsNotAPackage()
    {
        var path = output.Combine("notes.mfcpkg");
        await File.WriteAllTextAsync(path, "not a database at all, just some text that is long enough", Token);

        var result = await validator.ValidateAsync(path, Token);

        Assert.Equal(LibraryPackageProblemKind.NotAPackage, Assert.Single(result.Problems).Kind);
        Assert.Null(result.Manifest);
    }

    [Fact]
    public async Task Validate_SqliteFileOfAnotherApp_IsNotAPackage()
    {
        PackageFile.Execute(Package, "PRAGMA application_id = 0");

        var result = await validator.ValidateAsync(Package, Token);

        Assert.Equal(LibraryPackageProblemKind.NotAPackage, Assert.Single(result.Problems).Kind);
    }

    [Fact]
    public async Task Validate_MissingFile_IsUnreadable()
    {
        var result = await validator.ValidateAsync(output.Combine("gone.mfcpkg"), Token);

        Assert.Equal(LibraryPackageProblemKind.Unreadable, Assert.Single(result.Problems).Kind);
    }

    [Fact]
    public async Task Validate_FileLockedByAnotherProgram_IsUnreadable()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows enforces FileShare.None against SQLite.");
        await using var locked = new FileStream(Package, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var result = await validator.ValidateAsync(Package, Token);

        Assert.Equal(LibraryPackageProblemKind.Unreadable, Assert.Single(result.Problems).Kind);
    }

    [Fact]
    public async Task Validate_TruncatedPackage_IsDamaged()
    {
        await using (var file = new FileStream(Package, FileMode.Open, FileAccess.ReadWrite))
        {
            file.SetLength(file.Length / 2);
        }

        var result = await validator.ValidateAsync(Package, Token);

        Assert.Equal(LibraryPackageProblemKind.Damaged, result.FirstProblem!.Kind);
    }

    [Theory]
    [InlineData("2.0", LibraryPackageProblemKind.NewerFormat)]
    [InlineData("0.9", LibraryPackageProblemKind.UnsupportedOlderFormat)]
    public async Task Validate_OtherMajorFormat_IsRefusedWithTheWritersManifest(string version, LibraryPackageProblemKind expected)
    {
        PackageFile.Execute(Package, $"UPDATE {T.Manifest} SET value = '{version}' WHERE key = 'format_version'");

        var result = await validator.ValidateAsync(Package, Token);

        Assert.Equal(expected, Assert.Single(result.Problems).Kind);
        Assert.Equal(version, result.Manifest!.FormatVersion.ToString());
        Assert.Equal(version, result.FormatVersion.ToString());
        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task Validate_NewerMinorFormatWithAnUnknownKey_IsValid()
    {
        PackageFile.Execute(Package, $"UPDATE {T.Manifest} SET value = '1.7' WHERE key = 'format_version'; INSERT INTO {T.Manifest} VALUES ('faces', 'yes')");

        var result = await validator.ValidateAsync(Package, Token);

        Assert.True(result.IsValid, string.Join("; ", result.Problems));
        Assert.Equal("yes", result.Manifest!.Values["faces"]);
    }

    [Theory]
    [InlineData("DELETE FROM manifest WHERE key = 'package_id'")]
    [InlineData("UPDATE manifest SET value = 'lots' WHERE key = 'item_count'")]
    [InlineData("UPDATE manifest SET value = 'everything' WHERE key = 'scope'")]
    [InlineData("UPDATE manifest SET value = '[\"x\"]' WHERE key = 'embedding_models'")]
    public async Task Validate_BadManifest_IsInvalid(string change)
    {
        PackageFile.Execute(Package, change);

        var result = await validator.ValidateAsync(Package, Token);

        Assert.Contains(result.Problems, problem => problem.Kind == LibraryPackageProblemKind.InvalidManifest);
        Assert.Null(result.Manifest);
    }

    [Fact]
    public async Task Validate_RowWhoseParentIsGone_HasBrokenReferences()
    {
        PackageFile.Execute(Package, $"PRAGMA foreign_keys = OFF; DELETE FROM {T.Folders}");

        var result = await validator.ValidateAsync(Package, Token);

        var problem = Assert.Single(result.Problems);
        Assert.Equal(LibraryPackageProblemKind.BrokenReference, problem.Kind);
        Assert.Contains("items", problem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validate_ItemCountNotAsInTheManifest_IsInvalid()
    {
        PackageFile.Execute(Package, $"UPDATE {T.Manifest} SET value = '4' WHERE key = 'item_count'");

        var result = await validator.ValidateAsync(Package, Token);

        Assert.Equal(LibraryPackageProblemKind.ItemCountMismatch, Assert.Single(result.Problems).Kind);
    }

    [Fact]
    public async Task Validate_MissingTable_IsInvalid()
    {
        PackageFile.Execute(Package, $"DROP TABLE {T.Embeddings}");

        var result = await validator.ValidateAsync(Package, Token);

        Assert.Equal(LibraryPackageProblemKind.MissingTable, Assert.Single(result.Problems).Kind);
    }

    [Fact]
    public async Task Validate_LeavesTheFileUnchanged()
    {
        var before = await File.ReadAllBytesAsync(Package, Token);

        await validator.ValidateAsync(Package, Token);

        Assert.Equal(before, await File.ReadAllBytesAsync(Package, Token));
        Assert.Equal([Package], Directory.GetFiles(output.Path));
    }
}
