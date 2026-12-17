using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaFileClassifier.Desktop.Updates;
using MediaFileClassifier.Infrastructure.Abstractions.Updates;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Timing;
using Velopack.Locators;
using Velopack.Sources;

namespace MediaFileClassifier.Desktop.Tests.Updates;

/// <summary>
/// Feed selection and downloads of <see cref="VelopackAppUpdater"/> against a fake GitHub (E19-S05-T01, T03): no network,
/// no installed app; Velopack's own test locator stands in for the installation.
/// </summary>
public sealed class VelopackAppUpdaterTests : IDisposable
{
    private const string ListUrl = "https://api.github.com/repos/Raynir/media-file-classifier/releases?per_page=100&page=1";

    private static readonly DateTimeOffset Day = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly TemporaryFolder packages = new();
    private readonly FakeGitHub github = new();

    public void Dispose() => packages.Dispose();

    [Fact]
    public async Task Check_Stable_OffersTheNewestRelease()
    {
        github.Release("v1.7.0", Day, "win", "1.7.0");
        var updater = CreateUpdater("1.6.0");

        var update = await updater.CheckAsync(UpdateChannel.Stable, TestContext.Current.CancellationToken);

        Assert.Equal("1.7.0", update?.Version);
        Assert.Equal(Day, update?.ReleasedAt);
        Assert.Equal(new Uri("https://github.com/Raynir/media-file-classifier/releases/tag/v1.7.0"), update?.ReleasePage);
        Assert.False(update?.IsPrerelease);
    }

    [Fact]
    public async Task Check_Stable_WhenAnOlderLineHotfixWasPublishedLater_StillOffersTheNewerRelease()
    {
        github.Release("v1.7.0", Day, "win", "1.7.0");
        github.Release("v1.6.1", Day.AddDays(2), "win", "1.6.1");
        var updater = CreateUpdater("1.6.0");

        var update = await updater.CheckAsync(UpdateChannel.Stable, TestContext.Current.CancellationToken);

        Assert.Equal("1.7.0", update?.Version);
    }

    [Fact]
    public async Task Check_Stable_WhenTwelveBetasWerePublishedAfterTheStableRelease_StillFindsIt()
    {
        github.Release("v1.7.0", Day, "win", "1.7.0");
        for (var i = 1; i <= 12; i++)
        {
            github.Release($"v1.8.0-beta.{i}", Day.AddDays(i), "beta", $"1.8.0-beta.{i}", prerelease: true);
        }

        var update = await CreateUpdater("1.6.0").CheckAsync(UpdateChannel.Stable, TestContext.Current.CancellationToken);

        Assert.Equal("1.7.0", update?.Version);
    }

    [Fact]
    public async Task Check_Stable_WhenOnlyBetasExist_FindsNothing()
    {
        github.Release("v1.7.0-beta.1", Day, "beta", "1.7.0-beta.1", prerelease: true);

        var update = await CreateUpdater("1.6.0").CheckAsync(UpdateChannel.Stable, TestContext.Current.CancellationToken);

        Assert.Null(update);
    }

    [Fact]
    public async Task Check_Stable_ReadsOnlyTheTenNewestFeeds()
    {
        for (var i = 1; i <= 12; i++)
        {
            github.Release($"v1.{i}.0", Day.AddDays(i), "win", $"1.{i}.0");
        }

        var update = await CreateUpdater("1.0.0").CheckAsync(UpdateChannel.Stable, TestContext.Current.CancellationToken);

        Assert.Equal("1.12.0", update?.Version);
        Assert.Equal(ChannelGithubSource.MaxReleases, github.FeedDownloads);
    }

    [Fact]
    public async Task Check_Beta_OffersTheNewestBeta()
    {
        github.Release("v1.7.0", Day, "win", "1.7.0");
        github.Release("v1.8.0-beta.1", Day.AddDays(1), "beta", "1.8.0-beta.1", prerelease: true);
        github.Release("v1.8.0-beta.2", Day.AddDays(2), "beta", "1.8.0-beta.2", prerelease: true);

        var update = await CreateUpdater("1.7.0").CheckAsync(UpdateChannel.Beta, TestContext.Current.CancellationToken);

        Assert.Equal("1.8.0-beta.2", update?.Version);
        Assert.True(update?.IsPrerelease);
    }

    [Fact]
    public async Task Check_Beta_OffersTheStableReleaseWhenItPassedTheNewestBeta()
    {
        github.Release("v1.8.0-beta.2", Day, "beta", "1.8.0-beta.2", prerelease: true);
        github.Release("v1.8.0", Day.AddDays(3), "win", "1.8.0");

        var update = await CreateUpdater("1.8.0-beta.1").CheckAsync(UpdateChannel.Beta, TestContext.Current.CancellationToken);

        Assert.Equal("1.8.0", update?.Version);
        Assert.False(update?.IsPrerelease);
    }

    [Fact]
    public async Task Check_Beta_AsksGitHubForTheReleaseListOnlyOnce()
    {
        github.Release("v1.7.0", Day, "win", "1.7.0");
        github.Release("v1.8.0-beta.1", Day.AddDays(1), "beta", "1.8.0-beta.1", prerelease: true);

        await CreateUpdater("1.6.0").CheckAsync(UpdateChannel.Beta, TestContext.Current.CancellationToken);

        Assert.Equal(1, github.ListDownloads);
    }

    [Fact]
    public async Task Check_WhenTheNewestIsTheRunningVersion_FindsNothing()
    {
        github.Release("v1.6.0", Day, "win", "1.6.0");

        var update = await CreateUpdater("1.6.0").CheckAsync(UpdateChannel.Stable, TestContext.Current.CancellationToken);

        Assert.Null(update);
    }

    [Fact]
    public async Task Check_SkipsReleasesWithoutTheChannelsFeed()
    {
        github.Release("v1.9.0", Day.AddDays(5), feedChannel: null, version: "1.9.0");
        github.Release("v1.7.0", Day, "win", "1.7.0");

        var update = await CreateUpdater("1.6.0").CheckAsync(UpdateChannel.Stable, TestContext.Current.CancellationToken);

        Assert.Equal("1.7.0", update?.Version);
    }

    [Fact]
    public async Task Check_WhenGitHubCannotBeReached_ThrowsUpdateCheckException()
    {
        github.ListFailure = new HttpRequestException("offline");

        await Assert.ThrowsAsync<UpdateCheckException>(
            () => CreateUpdater("1.6.0").CheckAsync(UpdateChannel.Stable, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Check_WhenTheListIsNotJson_ThrowsUpdateCheckException()
    {
        github.ListOverride = "<html>rate limited</html>";

        await Assert.ThrowsAsync<UpdateCheckException>(
            () => CreateUpdater("1.6.0").CheckAsync(UpdateChannel.Stable, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Check_WhenAFeedIsDamaged_ThrowsUpdateCheckException()
    {
        github.Release("v1.7.0", Day, "win", "1.7.0");
        github.DamageFeeds = true;

        await Assert.ThrowsAsync<UpdateCheckException>(
            () => CreateUpdater("1.6.0").CheckAsync(UpdateChannel.Stable, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Check_WhenCancelled_Cancels()
    {
        github.Release("v1.7.0", Day, "win", "1.7.0");
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CreateUpdater("1.6.0").CheckAsync(UpdateChannel.Stable, cancelled.Token));
    }

    [Fact]
    public async Task Check_InABuildThatIsNotInstalled_NeverAsksGitHub()
    {
        // Velopack's default locator for this platform: the test host isn't an installed app.
        var updater = new VelopackAppUpdater("1.6.0", downloader: github, locator: VelopackLocator.CreateDefaultForPlatform());

        Assert.False(updater.CanUpdate);
        Assert.Equal("1.6.0", updater.CurrentVersion);
        Assert.Null(updater.Downloaded);
        Assert.Null(updater.CurrentReleaseNotes());
        Assert.Null(await updater.CheckAsync(UpdateChannel.Stable, TestContext.Current.CancellationToken));
        Assert.Equal(0, github.ListDownloads);
        updater.ApplyAfterExit(restart: true);
    }

    [Fact]
    public void Installed_ReportsTheInstalledVersion()
    {
        var updater = CreateUpdater("1.6.0");

        Assert.True(updater.CanUpdate);
        Assert.Equal("1.6.0", updater.CurrentVersion);
        Assert.Null(updater.Downloaded);
    }

    [Fact]
    public async Task Download_WithAMatchingHash_KeepsTheVerifiedPackage()
    {
        github.Release("v1.7.0", Day, "win", "1.7.0");
        var updater = CreateUpdater("1.6.0");
        var update = await updater.CheckAsync(UpdateChannel.Stable, TestContext.Current.CancellationToken);
        var percents = new SyncProgress();

        await updater.DownloadAsync(update!, percents, TestContext.Current.CancellationToken);

        Assert.True(File.Exists(Path.Combine(packages.Path, "MediaFileClassifier-1.7.0-full.nupkg")));
        Assert.Empty(Directory.GetFiles(packages.Path, "*.partial"));
        Assert.Equal([50, 100], percents.Values.Where(percent => percent is 50 or 100).Distinct().Order());
    }

    [Fact]
    public async Task Download_WithAWrongHash_ThrowsVerificationAndLeavesNoFile()
    {
        github.Release("v1.7.0", Day, "win", "1.7.0");
        github.CorruptPackages = true;
        var updater = CreateUpdater("1.6.0");
        var update = await updater.CheckAsync(UpdateChannel.Stable, TestContext.Current.CancellationToken);

        var failure = await Assert.ThrowsAsync<UpdateDownloadException>(
            () => updater.DownloadAsync(update!, null, TestContext.Current.CancellationToken));

        Assert.Equal(UpdateDownloadFailure.Verification, failure.Failure);
        Assert.Null(updater.Downloaded);
        Assert.Empty(Directory.GetFiles(packages.Path, "*.nupkg"));
        Assert.Empty(Directory.GetFiles(packages.Path, "*.partial"));
    }

    [Fact]
    public async Task Download_WhenTheConnectionBreaks_ThrowsNetworkFailure()
    {
        github.Release("v1.7.0", Day, "win", "1.7.0");
        github.PackageFailure = new HttpRequestException("cut");
        var updater = CreateUpdater("1.6.0");
        var update = await updater.CheckAsync(UpdateChannel.Stable, TestContext.Current.CancellationToken);

        var failure = await Assert.ThrowsAsync<UpdateDownloadException>(
            () => updater.DownloadAsync(update!, null, TestContext.Current.CancellationToken));

        Assert.Equal(UpdateDownloadFailure.Network, failure.Failure);
    }

    [Fact]
    public async Task Download_Cancelled_Cancels_AndLeavesNoPartialFile()
    {
        github.Release("v1.7.0", Day, "win", "1.7.0");
        github.HoldPackages = true;
        var updater = CreateUpdater("1.6.0");
        var update = await updater.CheckAsync(UpdateChannel.Stable, TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var download = updater.DownloadAsync(update!, null, cancellation.Token);
        await github.PackageRequested.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
        Assert.Empty(Directory.GetFiles(packages.Path, "*.partial"));
        Assert.Null(updater.Downloaded);
    }

    [Fact]
    public async Task Download_OfAnUpdateFromAnotherUpdater_IsRefused()
    {
        var updater = CreateUpdater("1.6.0");
        var foreign = new AvailableUpdate("1.7.0", null, 1, null, new Uri("https://example.test/r"));

        await Assert.ThrowsAsync<ArgumentException>(() => updater.DownloadAsync(foreign, null, TestContext.Current.CancellationToken));
    }

    private VelopackAppUpdater CreateUpdater(string installed)
        => new(installed, downloader: github, locator: new TestVelopackLocator("MediaFileClassifier", installed, packages.Path));

    // Progress<T> posts to a context; this one records at once.
    private sealed class SyncProgress : IProgress<int>
    {
        public List<int> Values { get; } = [];

        public void Report(int value) => Values.Add(value);
    }

    private sealed class FakeGitHub : IFileDownloader
    {
        private readonly List<Dictionary<string, object?>> releases = [];
        private readonly Dictionary<string, string> feeds = [];
        private readonly Dictionary<string, byte[]> files = [];

        public int ListDownloads { get; private set; }

        public int FeedDownloads { get; private set; }

        public Exception? ListFailure { get; set; }

        public string? ListOverride { get; set; }

        public bool DamageFeeds { get; set; }

        public bool CorruptPackages { get; set; }

        public bool HoldPackages { get; set; }

        public Exception? PackageFailure { get; set; }

        public TaskCompletionSource PackageRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release(string tag, DateTimeOffset published, string? feedChannel, string version, bool prerelease = false)
        {
            var assets = new List<Dictionary<string, string>>();
            if (feedChannel is not null)
            {
                var feedUrl = $"https://github.test/{tag}/releases.{feedChannel}.json";
                var fileName = $"MediaFileClassifier-{version}-full.nupkg";
                var content = Encoding.UTF8.GetBytes($"package of {version}");
                files[$"https://github.test/{tag}/{fileName}"] = content;
                feeds[feedUrl] = JsonSerializer.Serialize(new
                {
                    Assets = new[]
                    {
                        new
                        {
                            PackageId = "MediaFileClassifier",
                            Version = version,
                            Type = "Full",
                            FileName = fileName,
                            SHA1 = Convert.ToHexString(SHA1.HashData(content)),
                            SHA256 = Convert.ToHexString(SHA256.HashData(content)),
                            Size = content.Length,
                            NotesMarkdown = $"Notes of {version}",
                            NotesHTML = string.Empty,
                        },
                    },
                });
                assets.Add(Asset($"releases.{feedChannel}.json", feedUrl));
                assets.Add(Asset(fileName, $"https://github.test/{tag}/{fileName}"));
            }

            releases.Add(new Dictionary<string, object?>
            {
                ["name"] = tag,
                ["prerelease"] = prerelease,
                ["published_at"] = published.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
                ["assets"] = assets,
            });
        }

        public Task<string> DownloadString(string url, IDictionary<string, string>? headers = null, double timeout = 30)
        {
            if (url == ListUrl)
            {
                ListDownloads++;
                if (ListFailure is { } failure)
                {
                    return Task.FromException<string>(failure);
                }

                return Task.FromResult(ListOverride ?? JsonSerializer.Serialize(releases));
            }

            FeedDownloads++;
            return feeds.TryGetValue(url, out var feed)
                ? Task.FromResult(DamageFeeds ? "{ not json" : feed)
                : Task.FromException<string>(new HttpRequestException($"404 {url}"));
        }

        public Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers = null, double timeout = 30)
            => DownloadString(url, headers, timeout).ContinueWith(task => Encoding.UTF8.GetBytes(task.Result), TaskScheduler.Default);

        public async Task DownloadFile(string url, string targetFile, Action<int> progress, IDictionary<string, string>? headers = null, double timeout = 30, CancellationToken cancelToken = default)
        {
            PackageRequested.TrySetResult();
            if (PackageFailure is { } failure)
            {
                throw failure;
            }

            if (HoldPackages)
            {
                await TestWait.NeverAsync(cancelToken);
            }

            progress(50);
            var content = files[url];
            await File.WriteAllBytesAsync(targetFile, CorruptPackages ? [.. content, 0] : content, cancelToken);
            progress(100);
        }

        private static Dictionary<string, string> Asset(string name, string url)
            => new() { ["name"] = name, ["url"] = url, ["browser_download_url"] = url };
    }
}
