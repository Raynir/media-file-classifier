namespace MediaFileClassifier.Infrastructure.Abstractions.Libraries;

/// <summary>
/// Result of a database integrity check.
/// </summary>
/// <param name="Problems">Problems SQLite reported; empty if the database is intact.</param>
public sealed record IntegrityCheckResult(IReadOnlyList<string> Problems)
{
    /// <summary>
    /// Gets a value indicating whether the database is intact.
    /// </summary>
    public bool IsOk => Problems.Count == 0;

    /// <summary>
    /// Gets a value indicating whether the check couldn't run, e.g. because another program holds the file, so
    /// <see cref="Problems"/> doesn't mean that the database is damaged.
    /// </summary>
    public bool CouldNotRun { get; init; }
}
