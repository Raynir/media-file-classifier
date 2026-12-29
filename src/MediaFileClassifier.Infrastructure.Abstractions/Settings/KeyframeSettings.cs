namespace MediaFileClassifier.Infrastructure.Abstractions.Settings;

/// <summary>
/// How the keyframes of videos are chosen for analysis (E06-S13). They're app settings, because the cost depends on the
/// computer.
/// </summary>
public static class KeyframeSettings
{
    /// <summary>
    /// The longest video, in minutes, whose every frame is checked for scene changes unless the user changes it.
    /// </summary>
    public const int DefaultFullDetectionMinutes = 10;

    /// <summary>
    /// The largest value of <see cref="FullDetectionMinutes"/>.
    /// </summary>
    public const int MaxFullDetectionMinutes = 240;

    /// <summary>
    /// Whether keyframes are chosen at scene changes. When off, they are spread evenly.
    /// </summary>
    public static readonly BooleanSetting DetectScenes = new(
        "processing.detectScenes", SettingScope.App, SettingCategories.Processing, "Setting_DetectScenes", defaultValue: true)
    {
        HelpKey = "Setting_DetectScenes_Help",
        Order = 220,
    };

    /// <summary>
    /// Up to which duration, in minutes, every frame is checked for scene changes. Longer videos are checked quickly, by
    /// the frames their codec stores whole; 0 checks every video quickly.
    /// </summary>
    public static readonly IntegerSetting FullDetectionMinutes = new(
        "processing.fullSceneDetectionMinutes",
        SettingScope.App,
        SettingCategories.Processing,
        "Setting_FullSceneDetectionMinutes",
        DefaultFullDetectionMinutes,
        0,
        MaxFullDetectionMinutes)
    {
        HelpKey = "Setting_FullSceneDetectionMinutes_Help",
        Order = 230,
    };
}
