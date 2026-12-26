namespace MediaFileClassifier.UseCases.Libraries.ScheduledBackups;

/// <summary>
/// How an automatic backup ended.
/// </summary>
public enum AutomaticBackupOutcome
{
    /// <summary>It was made.</summary>
    Made,

    /// <summary>It failed.</summary>
    Failed,

    /// <summary>It was stopped: by the user, a restore, or the library closing. That isn't a failure.</summary>
    Cancelled,
}

/// <summary>
/// Decides when an open library's overdue backup may start: some minutes after opening, and not again soon after a try.
/// It measures with the clock's timestamps, so setting the computer's clock doesn't change the waits. Not thread-safe.
/// </summary>
/// <param name="clock">Clock.</param>
public sealed class AutomaticBackupTiming(TimeProvider clock)
{
    /// <summary>
    /// How long after the library opened, or its backup choices changed, a backup may start.
    /// </summary>
    public static readonly TimeSpan DefaultStartDelay = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How long after a failed or cancelled backup the next try waits while the library stays open.
    /// </summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromDays(1);

    /// <summary>
    /// How often to look for a drive that wasn't connected.
    /// </summary>
    public static readonly TimeSpan DriveCheckInterval = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The least time between two backups. Normally the last backup's time decides; this holds when it couldn't be
    /// remembered, which would make a backup due again at once.
    /// </summary>
    private static readonly TimeSpan RestAfterBackup = TimeSpan.FromHours(12);

    private long startedAt = clock.GetTimestamp();
    private Wait? rest;
    private Wait? driveCheck;

    /// <summary>
    /// Gets or sets <see cref="DefaultStartDelay"/>, which the smoke tool shortens.
    /// </summary>
    public TimeSpan StartDelay { get; set; } = DefaultStartDelay;

    /// <summary>
    /// Gets a value indicating whether it is waiting after the last try, so a backup that is due won't start yet.
    /// </summary>
    public bool IsResting => rest is { } wait && !IsOver(wait);

    /// <summary>
    /// Gets a value indicating whether it's time to look if the backup folder's drive is connected again.
    /// </summary>
    public bool ShouldCheckDrive => driveCheck is { } wait && IsOver(wait);

    /// <summary>
    /// Starts over: the library was opened, or its backup choices changed.
    /// </summary>
    public void Restart()
    {
        startedAt = clock.GetTimestamp();
        rest = null;
        driveCheck = null;
    }

    /// <summary>
    /// Says that an automatic backup ended.
    /// </summary>
    /// <param name="outcome">How.</param>
    public void Ended(AutomaticBackupOutcome outcome)
    {
        rest = new Wait(clock.GetTimestamp(), outcome == AutomaticBackupOutcome.Made ? RestAfterBackup : RetryDelay);
        driveCheck = null;
    }

    /// <summary>
    /// Says whether the backup folder's drive is connected, after a backup failed because the folder wasn't found.
    /// </summary>
    /// <param name="connected">Whether it is. After it was missing, this lets the backup start without the retry delay.</param>
    public void DriveChecked(bool connected)
    {
        if (!connected)
        {
            driveCheck = new Wait(clock.GetTimestamp(), DriveCheckInterval);
        }
        else if (driveCheck is not null)
        {
            driveCheck = null;
            rest = null;
        }
    }

    /// <summary>
    /// Gets whether an automatic backup may start now, as far as the time goes.
    /// </summary>
    /// <param name="interval">How often one is made.</param>
    /// <param name="lastBackupAt">The last successful backup of any kind.</param>
    /// <returns><see langword="true"/> when one is overdue and the waits are over.</returns>
    public bool MayStart(BackupInterval interval, DateTimeOffset? lastBackupAt) =>
        BackupSchedule.IsOverdue(interval, lastBackupAt, clock.GetUtcNow()) && IsOver(new Wait(startedAt, StartDelay)) && (rest is not { } wait || IsOver(wait));

    private bool IsOver(Wait wait) => clock.GetElapsedTime(wait.From) >= wait.Length;

    private readonly record struct Wait(long From, TimeSpan Length);
}
