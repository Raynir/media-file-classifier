#if DEBUG
using MediaFileClassifier.Infrastructure.Abstractions.Updates;

namespace MediaFileClassifier.Desktop.Updates;

/// <summary>
/// With <c>--simulate-update</c> in a Debug build, offers a made-up release and "downloads" it in a few seconds, so the
/// update UI (E19-S05) can be tried and smoke-tested without an installed build. Nothing is ever applied.
/// </summary>
/// <param name="currentVersion">The running version.</param>
internal sealed class SimulatedAppUpdater(string currentVersion) : IAppUpdater
{
    // Not a raw string: its "## " lines would read as preprocessor directives in a Release build, which skips this file.
    private static readonly string Notes = string.Join(
        '\n',
        "## Added",
        string.Empty,
        "- Search suggestions remember **recent** searches.",
        "- A [release page](https://github.com/Raynir/media-file-classifier/releases) link.",
        string.Empty,
        "## Fixed",
        string.Empty,
        "- Thumbnails of `.heic` files.",
        "  The fix covers rotated photos too.");

    private AvailableUpdate? downloaded;

    /// <inheritdoc />
    public bool CanUpdate => true;

    /// <inheritdoc />
    public string CurrentVersion => currentVersion;

    /// <inheritdoc />
    public AvailableUpdate? Downloaded => downloaded;

    /// <inheritdoc />
    public Task<AvailableUpdate?> CheckAsync(UpdateChannel channel, CancellationToken cancellationToken)
        => Task.FromResult<AvailableUpdate?>(new AvailableUpdate(
            channel == UpdateChannel.Beta ? "99.0.0-beta.1" : "99.0.0",
            new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero),
            58L * 1024 * 1024,
            Notes,
            new Uri("https://github.com/Raynir/media-file-classifier/releases")));

    /// <inheritdoc />
    public async Task DownloadAsync(AvailableUpdate update, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        for (var percent = 0; percent <= 100; percent += 10)
        {
            progress?.Report(percent);
            await Task.Delay(TimeSpan.FromMilliseconds(200), TimeProvider.System, cancellationToken).ConfigureAwait(false);
        }

        downloaded = update;
    }

    /// <inheritdoc />
    public string? CurrentReleaseNotes() => Notes;

    /// <inheritdoc />
    public void ApplyAfterExit(bool restart)
    {
        // Nothing to apply in a simulation.
    }
}
#endif
