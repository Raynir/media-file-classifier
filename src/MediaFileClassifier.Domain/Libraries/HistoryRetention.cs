namespace MediaFileClassifier.Domain.Libraries;

/// <summary>
/// How long a library keeps its edit history (D1170).
/// </summary>
public enum HistoryRetention
{
    /// <summary>One year, the default.</summary>
    OneYear,

    /// <summary>30 days.</summary>
    ThirtyDays,

    /// <summary>90 days.</summary>
    NinetyDays,

    /// <summary>Two years.</summary>
    TwoYears,

    /// <summary>Entries are never deleted for their age.</summary>
    Forever,
}

/// <summary>
/// Extensions of <see cref="HistoryRetention"/>.
/// </summary>
public static class HistoryRetentionExtensions
{
    /// <summary>
    /// Gets the time before which entries are too old.
    /// </summary>
    /// <param name="retention">The setting.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The time, or <see langword="null"/> if entries are kept forever.</returns>
    public static DateTimeOffset? CutoffAt(this HistoryRetention retention, DateTimeOffset now) => retention switch
    {
        HistoryRetention.ThirtyDays => now.AddDays(-30),
        HistoryRetention.NinetyDays => now.AddDays(-90),
        HistoryRetention.OneYear => now.AddYears(-1),
        HistoryRetention.TwoYears => now.AddYears(-2),
        _ => null,
    };
}
