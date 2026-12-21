using MediaFileClassifier.Desktop.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Testing.Platform;

namespace MediaFileClassifier.Desktop.Tests.Platform;

/// <summary>
/// Tests of the type mapping of <see cref="WindowsFileDialogs"/>, and of <see cref="FakeFileDialogs"/>. The dialogs
/// themselves are native and are not shown here.
/// </summary>
public sealed class WindowsFileDialogsTests
{
    private static readonly FileTypeFilter Package = new("Package", ["*.mfcpkg"]);
    private static readonly FileTypeFilter Csv = new("CSV", ["*.csv"]);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void ToPickerTypes_KeepsNamesPatternsAndOrder()
    {
        var types = WindowsFileDialogs.ToPickerTypes([Package, Csv]);

        Assert.NotNull(types);
        Assert.Equal(["Package", "CSV"], types.Select(type => type.Name));
        Assert.Equal(["*.mfcpkg"], types[0].Patterns);
    }

    [Fact]
    public void ToPickerTypes_NoTypes_MeansAllFiles() => Assert.Null(WindowsFileDialogs.ToPickerTypes([]));

    [Theory]
    [InlineData("*.mfcpkg", "mfcpkg")]
    [InlineData("*.*", null)]
    [InlineData("*", null)]
    public void GetDefaultExtension_IsTheFirstPatternsExtension(string pattern, string? expected)
        => Assert.Equal(expected, WindowsFileDialogs.GetDefaultExtension([new FileTypeFilter("T", [pattern])]));

    [Fact]
    public void GetDefaultExtension_NoTypesOrPatterns_IsNone()
    {
        Assert.Null(WindowsFileDialogs.GetDefaultExtension([]));
        Assert.Null(WindowsFileDialogs.GetDefaultExtension([new FileTypeFilter("T", [])]));
    }

    [Fact]
    public async Task FakeDialogs_AnswerTheSetPathsAndRecordTheRequests()
    {
        var dialogs = new FakeFileDialogs { SavePath = @"C:\out\a.mfcpkg", OpenPath = @"C:\in\b.mfcpkg" };
        var save = new SaveFileRequest("Save", "a.mfcpkg", [Package]);
        var open = new OpenFileRequest("Open", [Package]);

        Assert.Equal(@"C:\out\a.mfcpkg", await dialogs.PickSaveFileAsync(save, Token));
        Assert.Equal(@"C:\in\b.mfcpkg", await dialogs.PickOpenFileAsync(open, Token));
        Assert.Equal([save], dialogs.SaveRequests);
        Assert.Equal([open], dialogs.OpenRequests);
    }

    [Fact]
    public async Task FakeDialogs_NothingSet_IsTheUserCancelling()
    {
        var dialogs = new FakeFileDialogs();

        Assert.Null(await dialogs.PickSaveFileAsync(new SaveFileRequest("Save", "a.csv", []), Token));
        Assert.Null(await dialogs.PickOpenFileAsync(new OpenFileRequest("Open", []), Token));
    }

    [Fact]
    public async Task FakeDialogs_WithAnError_Fail()
    {
        var dialogs = new FakeFileDialogs { Error = new IOException("boom") };

        await Assert.ThrowsAsync<IOException>(() => dialogs.PickOpenFileAsync(new OpenFileRequest("Open", []), Token));
    }
}
