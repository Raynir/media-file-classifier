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
    /// Slow down on battery: no new AI work, and one item at a time in the other pools.
    /// </summary>
    public static readonly BooleanSetting SlowDownOnBattery = new(
        "processing.slowDownOnBattery", SettingScope.App, SettingCategories.Processing, "Setting_SlowDownOnBattery", defaultValue: false)
    {
        HelpKey = "Setting_SlowDownOnBattery_Help",
        Order = 130,
    };

    /// <summary>
    /// Slow down while the user uses the computer: half the limits, and one AI item at a time.
    /// </summary>
    public static readonly BooleanSetting SlowDownWhileActive = new(
        "processing.slowDownWhileActive", SettingScope.App, SettingCategories.Processing, "Setting_SlowDownWhileActive", defaultValue: false)
    {
        HelpKey = "Setting_SlowDownWhileActive_Help",
        Order = 140,
    };

    /// <summary>
    /// How many minutes without input make the computer idle.
    /// </summary>
    public static readonly IntegerSetting IdleAfterMinutes = new(
        "processing.idleAfterMinutes", SettingScope.App, SettingCategories.Processing, "Setting_IdleAfterMinutes", defaultValue: 2, minimum: 1, maximum: 60)
    {
        HelpKey = "Setting_IdleAfterMinutes_Help",
        Order = 150,
    };
}
