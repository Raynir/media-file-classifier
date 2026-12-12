using MediaFileClassifier.Infrastructure.Paths;
using MediaFileClassifier.Testing.Files;

namespace MediaFileClassifier.Infrastructure.Tests.Paths;

/// <summary>
/// Tests for <see cref="AppDataUsageMeter"/> (MFC-865): the size of the app data folder shown in Settings &gt; General.
/// </summary>
public sealed class AppDataUsageMeterTests : IDisposable
{
    private readonly TemporaryFolder folder = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => folder.Dispose();

    [Fact]
    public async Task MeasureAsync_SumsEveryFileInTheDataFolder()
    {
        var paths = new AppPaths(folder.Path);
        Directory.CreateDirectory(paths.LogsDirectory);
        Directory.CreateDirectory(Path.Combine(paths.CacheDirectory, "thumbnails"));
        await File.WriteAllBytesAsync(paths.SettingsFile, new byte[100], Token);
        await File.WriteAllBytesAsync(Path.Combine(paths.LogsDirectory, "mfc-1.log"), new byte[250], Token);
        await File.WriteAllBytesAsync(Path.Combine(paths.CacheDirectory, "thumbnails", "a.webp"), new byte[4000], Token);

        var size = await new AppDataUsageMeter(paths).MeasureAsync(Token);

        Assert.Equal(4350, size);
    }

    [Fact]
    public async Task MeasureAsync_WithoutTheFolder_IsZero()
    {
        var size = await new AppDataUsageMeter(new AppPaths(folder.Combine("missing"))).MeasureAsync(Token);

        Assert.Equal(0, size);
    }
}
