using MediaFileClassifier.Infrastructure.Abstractions.Updates;

namespace MediaFileClassifier.UseCases.Updates;

/// <summary>
/// The updater of a head that has none of its own (Android, tests): it can't update and never finds anything.
/// </summary>
internal sealed class UnavailableAppUpdater : IAppUpdater
{
    /// <inheritdoc />
    public bool CanUpdate => false;

    /// <inheritdoc />
    public string CurrentVersion => "0.0.0";

    /// <inheritdoc />
    public AvailableUpdate? Downloaded => null;

    /// <inheritdoc />
    public Task<AvailableUpdate?> CheckAsync(UpdateChannel channel, CancellationToken cancellationToken) => Task.FromResult<AvailableUpdate?>(null);

    /// <inheritdoc />
    public Task DownloadAsync(AvailableUpdate update, IProgress<int>? progress, CancellationToken cancellationToken)
        => throw new InvalidOperationException("This build can't update itself.");

    /// <inheritdoc />
    public string? CurrentReleaseNotes() => null;

    /// <inheritdoc />
    public void ApplyAfterExit(bool restart)
    {
    }
}
