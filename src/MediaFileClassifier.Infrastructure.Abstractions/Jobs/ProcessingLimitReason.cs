namespace MediaFileClassifier.Infrastructure.Abstractions.Jobs;

/// <summary>
/// Why processing doesn't run at full speed (E05-S06). When several reasons are equally strict, the first one here is
/// the one to show.
/// </summary>
public enum ProcessingLimitReason
{
    /// <summary>
    /// Nothing limits processing.
    /// </summary>
    None,

    /// <summary>
    /// It's outside the hours for AI analysis (D1024, MFC-618).
    /// </summary>
    Schedule,

    /// <summary>
    /// The computer runs on battery.
    /// </summary>
    Battery,

    /// <summary>
    /// The user is using the computer (D1023).
    /// </summary>
    InUse,
}
