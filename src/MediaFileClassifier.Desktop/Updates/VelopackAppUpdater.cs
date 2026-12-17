using System.Text.Json;
using MediaFileClassifier.Infrastructure.Abstractions.Updates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Velopack;
using Velopack.Exceptions;
using Velopack.Locators;
using Velopack.Sources;

namespace MediaFileClassifier.Desktop.Updates;

/// <summary>
/// Updates the app with Velopack from GitHub Releases (D830, E19-S05). Stable follows the channel <c>win</c>, Beta
/// follows <c>beta</c> and <c>win</c> and offers whichever is newer, so a Beta user also gets a stable release that
/// passed the last beta (D865, user 2026-12-17). Velopack never downgrades, so going back to Stable waits until Stable
/// passes the installed beta (D840).
/// </summary>
internal sealed partial class VelopackAppUpdater : IAppUpdater
{
    /// <summary>
    /// The repository whose GitHub Releases hold the feeds.
    /// </summary>
    public const string RepositoryUrl = "https://github.com/Raynir/media-file-classifier";

    /// <summary>The Velopack channel of stable releases (Velopack's default on Windows).</summary>
    public const string StableChannel = "win";

    /// <summary>The Velopack channel of prereleases.</summary>
    public const string BetaChannel = "beta";

    private const int DiskFullHResult = unchecked((int)0x80070070);

    private readonly string fallbackVersion;
    private readonly IFileDownloader? downloader;
    private readonly IVelopackLocator? locator;
    private readonly ILogger log;
    private readonly UpdateManager defaultManager;
    private AvailableUpdate? downloaded;

    /// <summary>
    /// Initializes a new instance of the <see cref="VelopackAppUpdater"/> class.
    /// </summary>
    /// <param name="fallbackVersion">The version to report when the build isn't installed, e.g. from the assembly.</param>
    /// <param name="logger">The log.</param>
    /// <param name="downloader">Downloads feeds and packages; tests give a fake one.</param>
    /// <param name="locator">Finds the installation; tests give a fake one.</param>
    public VelopackAppUpdater(string fallbackVersion, ILogger<VelopackAppUpdater>? logger = null, IFileDownloader? downloader = null, IVelopackLocator? locator = null)
    {
        this.fallbackVersion = fallbackVersion;
        this.downloader = downloader;
        this.locator = locator;
        log = (ILogger?)logger ?? NullLogger.Instance;
        defaultManager = CreateManager(StableChannel, new ChannelGithubSource.ReleaseList());
    }

    /// <inheritdoc />
    public bool CanUpdate => defaultManager.IsInstalled;

    /// <inheritdoc />
    public string CurrentVersion => defaultManager.CurrentVersion?.ToNormalizedString() ?? fallbackVersion;

    /// <inheritdoc />
    public AvailableUpdate? Downloaded
    {
        get
        {
            if (!CanUpdate || defaultManager.UpdatePendingRestart is not { } pending)
            {
                return null;
            }

            // The one downloaded in this run, with its date and page; otherwise one left by an earlier run.
            return downloaded is { } known && known.Version == pending.Version.ToNormalizedString() ? known : ToUpdate(pending, null);
        }
    }

    /// <inheritdoc />
    public async Task<AvailableUpdate?> CheckAsync(UpdateChannel channel, CancellationToken cancellationToken)
    {
        if (!CanUpdate)
        {
            return null;
        }

        var list = new ChannelGithubSource.ReleaseList();
        string[] channels = channel == UpdateChannel.Beta ? [BetaChannel, StableChannel] : [StableChannel];
        (UpdateManager Manager, UpdateInfo Info)? best = null;
        foreach (var name in channels)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var manager = CreateManager(name, list);
            UpdateInfo? info;
            try
            {
                info = await manager.CheckForUpdatesAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsFeedFailure(ex))
            {
                throw new UpdateCheckException($"The {name} feed couldn't be read: {ex.Message}", ex);
            }

            if (info is not null && (best is null || info.TargetFullRelease.Version > best.Value.Info.TargetFullRelease.Version))
            {
                best = (manager, info);
            }
        }

        if (best is not { } found)
        {
            return null;
        }

        var target = found.Info.TargetFullRelease;
        return ToUpdate(target, ChannelGithubSource.PublishedAt(target)) with { Handle = found };
    }

    /// <inheritdoc />
    public async Task DownloadAsync(AvailableUpdate update, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (update.Handle is not ValueTuple<UpdateManager, UpdateInfo> handle)
        {
            throw new ArgumentException("The update doesn't come from this updater's check.", nameof(update));
        }

        var (manager, info) = handle;
        try
        {
            await manager.DownloadUpdatesAsync(info, percent => progress?.Report(percent), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            DeletePartialFiles();
            throw;
        }
        catch (ChecksumFailedException ex)
        {
            DeletePartialFiles();
            throw new UpdateDownloadException(UpdateDownloadFailure.Verification, ex.Message, ex);
        }
        catch (IOException ex) when (ex.HResult == DiskFullHResult)
        {
            DeletePartialFiles();
            throw new UpdateDownloadException(UpdateDownloadFailure.DiskFull, ex.Message, ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException or OperationCanceledException)
        {
            // A cut connection; HttpClient's own timeout ends as a cancellation the caller didn't ask for.
            throw new UpdateDownloadException(UpdateDownloadFailure.Network, ex.Message, ex);
        }

        downloaded = update;
    }

    /// <inheritdoc />
    public string? CurrentReleaseNotes()
    {
        if (!CanUpdate)
        {
            return null;
        }

        try
        {
            // The installed version's full package stays in the packages folder after an update.
            var current = defaultManager.CurrentVersion;
            return (locator ?? VelopackLocator.Current).GetLocalPackages()
                .FirstOrDefault(package => package.Type == VelopackAssetType.Full && package.Version == current)?.NotesMarkdown;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            LogNotesUnreadable(log, ex);
            return null;
        }
    }

    /// <inheritdoc />
    public void ApplyAfterExit(bool restart)
    {
        if (!CanUpdate || defaultManager.UpdatePendingRestart is not { } pending)
        {
            return;
        }

        LogApplying(log, pending.Version.ToNormalizedString(), restart);

        // Update.exe waits for this process to exit, applies the package and, if asked, starts the new version. Quietly
        // when the app only closes; with its small progress window when the user is waiting for the restart.
        defaultManager.WaitExitThenApplyUpdates(pending, silent: !restart, restart: restart);
    }

    private static bool IsFeedFailure(Exception ex)
        => ex is HttpRequestException or IOException or TimeoutException or JsonException or InvalidOperationException or FormatException
                or ArgumentException or UnauthorizedAccessException
            || (ex is OperationCanceledException && ex.InnerException is TimeoutException);

    private static AvailableUpdate ToUpdate(VelopackAsset asset, DateTimeOffset? releasedAt)
    {
        var version = asset.Version.ToNormalizedString();
        return new AvailableUpdate(
            version,
            releasedAt,
            asset.Size,
            string.IsNullOrWhiteSpace(asset.NotesMarkdown) ? null : asset.NotesMarkdown,
            new Uri($"{RepositoryUrl}/releases/tag/v{version}"));
    }

    private UpdateManager CreateManager(string channel, ChannelGithubSource.ReleaseList list)
        => new(new ChannelGithubSource(RepositoryUrl, channel, list, downloader), new UpdateOptions { ExplicitChannel = channel }, locator);

    private void DeletePartialFiles()
    {
        try
        {
            if ((locator ?? VelopackLocator.Current).PackagesDir is { } folder && Directory.Exists(folder))
            {
                foreach (var file in Directory.GetFiles(folder, "*.partial"))
                {
                    File.Delete(file);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Velopack deletes it before the next download anyway.
            LogPartialNotDeleted(log, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Applying update {Version} after exit, restart: {Restart}")]
    private static partial void LogApplying(ILogger logger, string version, bool restart);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The release notes of the installed version couldn't be read")]
    private static partial void LogNotesUnreadable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A partly downloaded update couldn't be deleted")]
    private static partial void LogPartialNotDeleted(ILogger logger, Exception exception);
}
