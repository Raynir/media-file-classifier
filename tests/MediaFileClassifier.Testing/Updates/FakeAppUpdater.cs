using MediaFileClassifier.Infrastructure.Abstractions.Updates;

namespace MediaFileClassifier.Testing.Updates;

/// <summary>
/// An <see cref="IAppUpdater"/> for tests: the release it finds is set, a check or download can fail or be held on a
/// gate, and every call is recorded.
/// </summary>
public sealed class FakeAppUpdater : IAppUpdater
{
    private readonly object gate = new();
    private TaskCompletionSource? downloadGate;

    /// <inheritdoc />
    public bool CanUpdate { get; set; } = true;

    /// <inheritdoc />
    public string CurrentVersion { get; set; } = "1.6.0";

    /// <inheritdoc />
    public AvailableUpdate? Downloaded { get; set; }

    /// <summary>
    /// Gets or sets what a check finds.
    /// </summary>
    public AvailableUpdate? Next { get; set; }

    /// <summary>
    /// Gets or sets an exception that a check throws.
    /// </summary>
    public Exception? CheckFailure { get; set; }

    /// <summary>
    /// Gets or sets an exception that a download throws.
    /// </summary>
    public Exception? DownloadFailure { get; set; }

    /// <summary>
    /// Gets or sets an exception that <see cref="ApplyAfterExit"/> throws, as when the installer's helper can't start.
    /// </summary>
    public Exception? ApplyFailure { get; set; }

    /// <summary>
    /// Gets or sets the release notes of the running version.
    /// </summary>
    public string? ReleaseNotes { get; set; }

    /// <summary>
    /// Gets the channel of each check, in order.
    /// </summary>
    public List<UpdateChannel> Checks { get; } = [];

    /// <summary>
    /// Gets the versions downloads started for.
    /// </summary>
    public List<string> Downloads { get; } = [];

    /// <summary>
    /// Gets the <c>restart</c> argument of each <see cref="ApplyAfterExit"/> call.
    /// </summary>
    public List<bool> Applied { get; } = [];

    /// <summary>
    /// Makes downloads wait until <see cref="ReleaseDownload"/>; they report progress when they start.
    /// </summary>
    public void HoldDownloads()
    {
        lock (gate)
        {
            downloadGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>
    /// Lets held downloads finish.
    /// </summary>
    public void ReleaseDownload()
    {
        lock (gate)
        {
            downloadGate?.TrySetResult();
        }
    }

    /// <inheritdoc />
    public Task<AvailableUpdate?> CheckAsync(UpdateChannel channel, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            Checks.Add(channel);
        }

        return CheckFailure is { } failure ? Task.FromException<AvailableUpdate?>(failure) : Task.FromResult(Next);
    }

    /// <inheritdoc />
    public async Task DownloadAsync(AvailableUpdate update, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        Task? held;
        lock (gate)
        {
            Downloads.Add(update.Version);
            held = downloadGate?.Task;
        }

        progress?.Report(40);
        if (held is not null)
        {
            await held.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (DownloadFailure is { } failure)
        {
            throw failure;
        }

        Downloaded = update;
    }

    /// <inheritdoc />
    public string? CurrentReleaseNotes() => ReleaseNotes;

    /// <inheritdoc />
    public void ApplyAfterExit(bool restart)
    {
        lock (gate)
        {
            Applied.Add(restart);
        }

        if (ApplyFailure is { } failure)
        {
            throw failure;
        }
    }
}
