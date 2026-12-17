namespace MediaFileClassifier.Infrastructure.Abstractions.Updates;

/// <summary>
/// Finds, downloads and applies new releases of the app (E19-S05, D837–D842). The desktop head implements it with
/// Velopack and GitHub Releases (D830); nothing is ever applied while the app runs: a downloaded update is applied by
/// <see cref="ApplyAfterExit"/> once the process has exited, or by the installer at the next start.
/// </summary>
public interface IAppUpdater
{
    /// <summary>
    /// Gets a value indicating whether this build can update itself: it was installed by Setup.exe or runs from the
    /// portable zip. A development build (<c>dotnet run</c>) can't, and never checks.
    /// </summary>
    bool CanUpdate { get; }

    /// <summary>
    /// Gets the running version, e.g. <c>1.6.0</c> or <c>1.7.0-beta.2</c>.
    /// </summary>
    string CurrentVersion { get; }

    /// <summary>
    /// Gets the update that is downloaded and waits to be applied, or <see langword="null"/>.
    /// </summary>
    AvailableUpdate? Downloaded { get; }

    /// <summary>
    /// Asks the release feed of a channel for a release newer than the running one.
    /// </summary>
    /// <param name="channel">The channel to check. Beta also offers stable releases newer than the newest beta.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>The newest release that is newer than the running one, or <see langword="null"/> when there is none.</returns>
    /// <exception cref="UpdateCheckException">The feed couldn't be read (offline, server error, damaged feed).</exception>
    Task<AvailableUpdate?> CheckAsync(UpdateChannel channel, CancellationToken cancellationToken);

    /// <summary>
    /// Downloads an update and verifies it against the feed's hash. Afterwards <see cref="Downloaded"/> holds it.
    /// A cancelled or failed download leaves no usable file behind.
    /// </summary>
    /// <param name="update">The update from <see cref="CheckAsync"/>.</param>
    /// <param name="progress">Receives the percentage done, 0 to 100.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <exception cref="UpdateDownloadException">The download failed or the file didn't pass the check.</exception>
    /// <returns>A task that completes when the update is downloaded and verified.</returns>
    Task DownloadAsync(AvailableUpdate update, IProgress<int>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the release notes stored in the running version's own package, for "What's new" after an update, or
    /// <see langword="null"/> when there are none.
    /// </summary>
    /// <returns>The notes as Markdown, or <see langword="null"/>.</returns>
    string? CurrentReleaseNotes();

    /// <summary>
    /// Starts the installer's helper, which waits for this process to exit, applies <see cref="Downloaded"/> and,
    /// with <paramref name="restart"/>, starts the new version. Call it last, after the app's clean exit (D851):
    /// nothing of the app may run afterwards. Does nothing when no update is downloaded.
    /// </summary>
    /// <param name="restart">Whether to start the app again after applying.</param>
    void ApplyAfterExit(bool restart);
}

/// <summary>
/// The release channels a user can follow (D840, D865).
/// </summary>
public enum UpdateChannel
{
    /// <summary>Tested releases: the Velopack channel <c>win</c>.</summary>
    Stable,

    /// <summary>Prereleases (<c>1.7.0-beta.1</c>, the Velopack channel <c>beta</c>), and stable releases newer than them.</summary>
    Beta,
}

/// <summary>
/// A release newer than the running one.
/// </summary>
/// <param name="Version">The version, e.g. <c>1.6.1</c>.</param>
/// <param name="ReleasedAt">When the release was published, when the feed says.</param>
/// <param name="Size">The download size in bytes of the full package (a delta, when used, is smaller).</param>
/// <param name="NotesMarkdown">The release notes stored in the package, as Markdown, or <see langword="null"/>.</param>
/// <param name="ReleasePage">The release's page on the web.</param>
public sealed record AvailableUpdate(string Version, DateTimeOffset? ReleasedAt, long Size, string? NotesMarkdown, Uri ReleasePage)
{
    /// <summary>
    /// Gets a value indicating whether the release is a prerelease (a Beta release).
    /// </summary>
    public bool IsPrerelease => Version.Contains('-', StringComparison.Ordinal);

    /// <summary>
    /// Gets the implementation's own data for the download, opaque to callers.
    /// </summary>
    public object? Handle { get; init; }
}

/// <summary>
/// Why an update download failed.
/// </summary>
public enum UpdateDownloadFailure
{
    /// <summary>No connection, a server error or a cut download.</summary>
    Network,

    /// <summary>Not enough space on the disk.</summary>
    DiskFull,

    /// <summary>The file didn't match the feed's hash; it was deleted.</summary>
    Verification,
}

/// <summary>
/// The release feed couldn't be read.
/// </summary>
public sealed class UpdateCheckException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="UpdateCheckException"/> class.</summary>
    public UpdateCheckException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="UpdateCheckException"/> class.</summary>
    /// <param name="message">The message.</param>
    public UpdateCheckException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="UpdateCheckException"/> class.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public UpdateCheckException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// An update download failed or didn't pass the check.
/// </summary>
public sealed class UpdateDownloadException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="UpdateDownloadException"/> class.</summary>
    public UpdateDownloadException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="UpdateDownloadException"/> class.</summary>
    /// <param name="message">The message.</param>
    public UpdateDownloadException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="UpdateDownloadException"/> class.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public UpdateDownloadException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="UpdateDownloadException"/> class.</summary>
    /// <param name="failure">Why it failed.</param>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public UpdateDownloadException(UpdateDownloadFailure failure, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Failure = failure;
    }

    /// <summary>
    /// Gets why the download failed.
    /// </summary>
    public UpdateDownloadFailure Failure { get; }
}
