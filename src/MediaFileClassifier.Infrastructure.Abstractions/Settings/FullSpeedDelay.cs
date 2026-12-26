namespace MediaFileClassifier.Infrastructure.Abstractions.Settings;

/// <summary>
/// How long the computer must be unused before processing runs at full speed again (D1023). The values are minutes.
/// </summary>
public enum FullSpeedDelay
{
    /// <summary>
    /// 1 minute.
    /// </summary>
    OneMinute = 1,

    /// <summary>
    /// 5 minutes.
    /// </summary>
    FiveMinutes = 5,

    /// <summary>
    /// 10 minutes.
    /// </summary>
    TenMinutes = 10,

    /// <summary>
    /// 30 minutes.
    /// </summary>
    ThirtyMinutes = 30,
}
