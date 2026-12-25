using MediaFileClassifier.Infrastructure.Abstractions.Jobs;

namespace MediaFileClassifier.Infrastructure.Abstractions.Settings;

/// <summary>
/// When background processing slows down (E05-S06). They're app settings, so each computer keeps its own.
/// </summary>
/// <remarks>
/// They aren't registered as <see cref="SettingDefinition"/> services yet, because every registered setting appears in
/// the settings window: the settings page of E05-S06 registers them, with their labels.
/// </remarks>
public static class ThrottlingSettings
{
    /// <summary>
    /// The level on battery (D1022).
    /// </summary>
    public static readonly ChoiceSetting<ProcessingLevel> OnBattery = new(
        "processing.levelOnBattery", SettingScope.App, SettingCategories.Processing, "Setting_LevelOnBattery", ProcessingLevel.SlowDown)
    {
        HelpKey = "Setting_LevelOnBattery_Help",
        Order = 130,
    };

    /// <summary>
    /// The level while the user uses the computer (D1022).
    /// </summary>
    public static readonly ChoiceSetting<ProcessingLevel> WhileInUse = new(
        "processing.levelWhileInUse", SettingScope.App, SettingCategories.Processing, "Setting_LevelWhileInUse", ProcessingLevel.FullSpeed)
    {
        HelpKey = "Setting_LevelWhileInUse_Help",
        Order = 140,
    };

    /// <summary>
    /// Whether mouse or keyboard input counts as using the computer (D1023). At least one of this and
    /// <see cref="FullScreenCounts"/> must stay on; if both are off anyway, both count.
    /// </summary>
    public static readonly BooleanSetting InputCounts = new(
        "processing.inputCountsAsInUse", SettingScope.App, SettingCategories.Processing, "Setting_InputCounts", defaultValue: true)
    {
        Order = 142,
    };

    /// <summary>
    /// Whether an app in full screen counts as using the computer (D1023).
    /// </summary>
    public static readonly BooleanSetting FullScreenCounts = new(
        "processing.fullScreenCountsAsInUse", SettingScope.App, SettingCategories.Processing, "Setting_FullScreenCounts", defaultValue: true)
    {
        Order = 144,
    };

    /// <summary>
    /// How long the computer must be unused before processing runs at full speed again (D1023).
    /// </summary>
    public static readonly ChoiceSetting<FullSpeedDelay> FullSpeedAfter = new(
        "processing.fullSpeedAfter", SettingScope.App, SettingCategories.Processing, "Setting_FullSpeedAfter", FullSpeedDelay.FiveMinutes)
    {
        Order = 146,
    };

    /// <summary>
    /// Whether AI analysis runs only between <see cref="ScheduleFrom"/> and <see cref="ScheduleTo"/> (D1024). Imports and
    /// thumbnails always run.
    /// </summary>
    public static readonly BooleanSetting ScheduleOn = new(
        "processing.scheduleOn", SettingScope.App, SettingCategories.Processing, "Setting_ScheduleOn", defaultValue: false)
    {
        Order = 150,
    };

    /// <summary>
    /// When AI analysis starts each day, in local time.
    /// </summary>
    public static readonly TimeSetting ScheduleFrom = new(
        "processing.scheduleFrom", SettingScope.App, SettingCategories.Processing, "Setting_ScheduleFrom", new TimeOnly(22, 0))
    {
        Order = 152,
    };

    /// <summary>
    /// When AI analysis stops, in local time: the next day if it's earlier than <see cref="ScheduleFrom"/>. Equal times
    /// limit nothing; the settings page doesn't accept them.
    /// </summary>
    public static readonly TimeSetting ScheduleTo = new(
        "processing.scheduleTo", SettingScope.App, SettingCategories.Processing, "Setting_ScheduleTo", new TimeOnly(7, 0))
    {
        Order = 154,
    };
}
