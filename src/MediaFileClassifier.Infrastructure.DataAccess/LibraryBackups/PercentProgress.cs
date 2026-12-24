namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryBackups;

/// <summary>
/// Reports bytes done as a part of a total, once per percent.
/// </summary>
/// <param name="total">The total bytes, which may be off: the part never goes over 1.</param>
/// <param name="report">Receives 0 to 1.</param>
internal sealed class PercentProgress(long total, Action<double>? report)
{
    private long done;
    private int percent = -1;

    /// <summary>
    /// Adds bytes.
    /// </summary>
    /// <param name="bytes">The bytes done since the last call.</param>
    public void Add(long bytes)
    {
        done += bytes;
        var now = total <= 0 ? 100 : (int)Math.Min(100, done * 100.0 / total);
        if (now > percent)
        {
            percent = now;
            report?.Invoke(now / 100.0);
        }
    }
}
