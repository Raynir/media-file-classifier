using System.Globalization;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.Processing;

/// <summary>
/// The words for why work is slow or waiting (E05-S06), for the status bar, the queue, the settings page and
/// the toast.
/// </summary>
/// <param name="localizer">UI strings.</param>
/// <param name="clock">Its time zone is the one times are shown in.</param>
public sealed class LimitText(Localizer localizer, TimeProvider clock)
{
    /// <summary>
    /// Why work is slow, as a short reason for the status bar.
    /// </summary>
    /// <param name="state">A state whose level isn't full speed.</param>
    /// <returns>E.g. "slower on battery".</returns>
    public string SlowStatus(ProcessingLimitState state) =>
        localizer.Get(IsBattery(state) ? "Limit_Status_SlowBattery" : "Limit_Status_SlowInUse");

    /// <summary>
    /// Why AI analysis waits, as a short reason for the status bar.
    /// </summary>
    /// <param name="state">A state that holds AI analysis.</param>
    /// <returns>E.g. "AI analysis waits until 22:00".</returns>
    public string HeldStatus(ProcessingLimitState state) => ByReason(state, "Limit_Status_Held");

    /// <summary>
    /// The sentence of the queue's banner.
    /// </summary>
    /// <param name="state">The state.</param>
    /// <param name="aiHeld">Whether AI analysis waits, rather than work only being slower.</param>
    /// <returns>A full sentence.</returns>
    public string Sentence(ProcessingLimitState state, bool aiHeld) =>
        state.IsIgnored ? localizer.Get("Limit_Banner_Ignored")
        : aiHeld ? ByReason(state, "Limit_Banner_Held")
        : localizer.Get(IsBattery(state) ? "Limit_Banner_SlowBattery" : "Limit_Banner_SlowInUse");

    /// <summary>
    /// The state of a held job in the queue.
    /// </summary>
    /// <param name="state">A state that holds AI analysis.</param>
    /// <returns>E.g. "Waits until 22:00".</returns>
    public string JobState(ProcessingLimitState state) => ByReason(state, "Limit_Job_");

    /// <summary>
    /// The settings page's live line.
    /// </summary>
    /// <param name="state">The state.</param>
    /// <param name="pausedByUser">Whether the user paused processing, which comes first.</param>
    /// <returns>E.g. "Now: slowed, on battery".</returns>
    public string Now(ProcessingLimitState state, bool pausedByUser)
    {
        var now = pausedByUser ? localizer.Get("Limit_Now_Paused")
            : state.IsIgnored ? localizer.Get("Limit_Now_Ignored")
            : state.Level == ProcessingLevel.FullSpeed ? localizer.Get("Limit_Now_Full")
            : state.Level == ProcessingLevel.PauseAi ? HeldStatus(state)
            : localizer.Get(IsBattery(state) ? "Limit_Now_SlowBattery" : "Limit_Now_SlowInUse");
        return localizer.Format("Limit_Now", now);
    }

    /// <summary>
    /// The toast for analysis started by hand while AI analysis is held.
    /// </summary>
    /// <param name="state">A state that holds AI analysis.</param>
    /// <param name="count">The items to analyze.</param>
    /// <returns>E.g. "Analysis of 12 items will start at 22:00.".</returns>
    public string Toast(ProcessingLimitState state, int count)
    {
        var key = "Limit_Toast_" + Suffix(state) + (count == 1 ? "_One" : "_Other");
        return localizer.Format(key, Format.Number(count), Time(state));
    }

    private static bool IsBattery(ProcessingLimitState state) => state.Reason == ProcessingLimitReason.Battery;

    private static string Suffix(ProcessingLimitState state) => state.Reason switch
    {
        ProcessingLimitReason.Battery => "Battery",
        ProcessingLimitReason.Schedule => state.Until is null ? "ScheduleNoTime" : "Schedule",
        _ => "InUse",
    };

    private string ByReason(ProcessingLimitState state, string prefix) => localizer.Format(prefix + Suffix(state), Time(state));

    private string Time(ProcessingLimitState state) => state.Until is { } until
        ? TimeZoneInfo.ConvertTime(until, clock.LocalTimeZone).ToString("t", CultureInfo.CurrentCulture)
        : string.Empty;
}
