using MediaFileClassifier.Infrastructure.Abstractions.Updates;

namespace MediaFileClassifier.Testing.Updates;

/// <summary>
/// Says whether another copy runs as the test wants it.
/// </summary>
public sealed class FakeRunningAppCopies : IRunningAppCopies
{
    /// <summary>
    /// Gets or sets a value indicating whether another copy runs.
    /// </summary>
    public bool AnotherRuns { get; set; }

    /// <inheritdoc />
    public bool IsAnotherRunning() => AnotherRuns;
}
