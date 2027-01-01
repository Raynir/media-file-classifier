namespace MediaFileClassifier.Ui.Notifications;

/// <summary>
/// The results of one or more jobs, in items.
/// </summary>
/// <param name="Imported">How many were imported.</param>
/// <param name="Analysed">How many were analysed.</param>
/// <param name="Failed">How many failed.</param>
public sealed record WorkTotals(int Imported = 0, int Analysed = 0, int Failed = 0)
{
    /// <summary>
    /// Adds other results.
    /// </summary>
    /// <param name="other">The other results.</param>
    /// <returns>The sum.</returns>
    public WorkTotals Plus(WorkTotals other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return new WorkTotals(Imported + other.Imported, Analysed + other.Analysed, Failed + other.Failed);
    }
}
