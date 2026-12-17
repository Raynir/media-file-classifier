using System.Text.Json;
using Velopack;
using Velopack.Sources;

namespace MediaFileClassifier.Desktop.Updates;

/// <summary>
/// Velopack's GitHub Releases source, reading further back (E19-S05-T03). Velopack's own source lists only the 10
/// newest releases and drops prereleases afterwards, so ten betas or older-line hotfixes in a row would hide the newest
/// stable release. This one lists 100 and keeps the <see cref="MaxReleases"/> newest that carry the channel's feed
/// (<c>releases.&lt;channel&gt;.json</c>). Velopack then merges their feeds and takes the highest version, so a hotfix
/// of an older line published later never hides a newer release.
/// </summary>
internal sealed class ChannelGithubSource : GithubSource
{
    /// <summary>
    /// How many releases with the channel's feed are read: each one is a small download.
    /// </summary>
    public const int MaxReleases = 10;

    private const int ListedReleases = 100;

    private readonly string feedName;
    private readonly ReleaseList list;

    /// <summary>
    /// Initializes a new instance of the <see cref="ChannelGithubSource"/> class.
    /// </summary>
    /// <param name="repoUrl">The repository, e.g. <c>https://github.com/Raynir/media-file-classifier</c>.</param>
    /// <param name="channel">The Velopack channel whose releases to read.</param>
    /// <param name="list">The release list, shared by the sources of one check so GitHub is asked once.</param>
    /// <param name="downloader">The downloader; tests give a fake one.</param>
    public ChannelGithubSource(string repoUrl, string channel, ReleaseList list, IFileDownloader? downloader = null)
        : base(repoUrl, accessToken: null, prerelease: true, downloader)
    {
        ArgumentNullException.ThrowIfNull(list);
        feedName = $"releases.{channel}.json";
        this.list = list;
    }

    /// <summary>
    /// Gets when the release holding an asset of the feed was published, or <see langword="null"/>.
    /// </summary>
    /// <param name="asset">An asset of the feed this source returned.</param>
    /// <returns>The publishing time.</returns>
    public static DateTimeOffset? PublishedAt(VelopackAsset asset)
        => asset is GitBaseAsset { Release.PublishedAt: { } published }
            ? new DateTimeOffset(DateTime.SpecifyKind(published, DateTimeKind.Utc))
            : null;

    /// <inheritdoc />
    protected override async Task<GithubRelease[]> GetReleases(bool includePrereleases)
    {
        var releases = await list.GetAsync(() => DownloadListAsync()).ConfigureAwait(false);
        return [.. releases
            .Where(release => includePrereleases || !release.Prerelease)
            .Where(release => release.Assets.Any(asset => string.Equals(asset.Name, feedName, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(release => release.PublishedAt)
            .Take(MaxReleases)];
    }

    private async Task<GithubRelease[]> DownloadListAsync()
    {
        var uri = new Uri(GetApiBaseUrl(RepoUri), $"repos{RepoUri.AbsolutePath}/releases?per_page={ListedReleases}&page=1");
        var json = await Downloader.DownloadString(uri.ToString(), GetRequestHeaders("application/vnd.github.v3+json")).ConfigureAwait(false);

        // Drafts aren't listed without a token, so test releases (D866) never show up.
        return JsonSerializer.Deserialize<GithubRelease[]>(json) ?? [];
    }

    /// <summary>
    /// The GitHub release list, fetched once and shared by the sources of one check.
    /// </summary>
    internal sealed class ReleaseList
    {
        private readonly object gate = new();
        private Task<GithubRelease[]>? fetch;

        /// <summary>
        /// Gets the list, fetching it the first time.
        /// </summary>
        /// <param name="download">Fetches the list.</param>
        /// <returns>The releases.</returns>
        public Task<GithubRelease[]> GetAsync(Func<Task<GithubRelease[]>> download)
        {
            lock (gate)
            {
                return fetch ??= download();
            }
        }
    }
}
