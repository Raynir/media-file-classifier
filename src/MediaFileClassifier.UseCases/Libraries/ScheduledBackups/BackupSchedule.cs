namespace MediaFileClassifier.UseCases.Libraries.ScheduledBackups;

/// <summary>
/// How often a library is backed up automatically (MFC-368).
/// </summary>
public enum BackupInterval
{
    /// <summary>Never.</summary>
    Off,

    /// <summary>A day after the last backup.</summary>
    Daily,

    /// <summary>Seven days after the last backup.</summary>
    Weekly,

    /// <summary>A calendar month after the last backup.</summary>
    Monthly,
}

/// <summary>
/// What a library's automatic backups do.
/// </summary>
/// <param name="Interval">How often one is made.</param>
/// <param name="KeepLast">How many are kept, <see cref="MinKeepLast"/> to <see cref="MaxKeepLast"/>.</param>
/// <param name="IncludeThumbnails">Whether they hold the thumbnails. The manual backup has its own choice.</param>
public sealed record AutomaticBackupOptions(
    BackupInterval Interval = BackupInterval.Off,
    int KeepLast = AutomaticBackupOptions.DefaultKeepLast,
    bool IncludeThumbnails = false)
{
    /// <summary>The fewest automatic backups that can be kept.</summary>
    public const int MinKeepLast = 1;

    /// <summary>The most automatic backups that can be kept.</summary>
    public const int MaxKeepLast = 50;

    /// <summary>How many are kept unless the user changes it.</summary>
    public const int DefaultKeepLast = 5;
}

/// <summary>
/// When the next automatic backup is due.
/// </summary>
public static class BackupSchedule
{
    /// <summary>
    /// How far ahead of the clock the last backup may be. Further ahead, the clock was wrong then or is now, and the time
    /// tells nothing.
    /// </summary>
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromDays(1);

    /// <summary>
    /// Gets when the next backup is due.
    /// </summary>
    /// <param name="interval">How often.</param>
    /// <param name="lastBackupAt">The last successful backup of any kind, or <see langword="null"/>.</param>
    /// <param name="now">The time now.</param>
    /// <returns>The time, which is <paramref name="now"/> when there's no usable last backup, or <see langword="null"/> when the schedule is off.</returns>
    public static DateTimeOffset? NextAt(BackupInterval interval, DateTimeOffset? lastBackupAt, DateTimeOffset now)
    {
        if (interval == BackupInterval.Off)
        {
            return null;
        }

        if (lastBackupAt is not { } last || last - now > ClockTolerance)
        {
            return now;
        }

        return interval switch
        {
            BackupInterval.Daily => last.AddDays(1),
            BackupInterval.Weekly => last.AddDays(7),
            _ => last.AddMonths(1),
        };
    }

    /// <summary>
    /// Gets whether a backup is due.
    /// </summary>
    /// <param name="interval">How often.</param>
    /// <param name="lastBackupAt">The last successful backup of any kind, or <see langword="null"/>.</param>
    /// <param name="now">The time now.</param>
    /// <returns><see langword="true"/> when the interval has passed, or no backup is known.</returns>
    public static bool IsOverdue(BackupInterval interval, DateTimeOffset? lastBackupAt, DateTimeOffset now) =>
        NextAt(interval, lastBackupAt, now) <= now;
}
