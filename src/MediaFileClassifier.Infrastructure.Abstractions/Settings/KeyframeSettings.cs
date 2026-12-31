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
    /// The most frames read of a video unless the user changes it (D1385).
    /// </summary>
    public const int DefaultMaxVideoFrames = 16;

    /// <summary>
    /// The smallest limit of <see cref="MaxVideoFrames"/>.
    /// </summary>
    public const int SmallestMaxVideoFrames = 4;

    /// <summary>
    /// The largest limit of <see cref="MaxVideoFrames"/>; past it there is only <see cref="NoVideoFrameLimit"/>.
    /// </summary>
    public const int LargestMaxVideoFrames = 256;

    /// <summary>
    /// The value of <see cref="MaxVideoFrames"/> that reads as many frames as a video needs (D1383).
    /// </summary>
    public const int NoVideoFrameLimit = 0;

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
    /// The most frames read of a video or animated image for analysis (D1382, D1384):
    /// <see cref="SmallestMaxVideoFrames"/> to <see cref="LargestMaxVideoFrames"/>, or <see cref="NoVideoFrameLimit"/>.
    /// Not registered with <c>AddSetting</c> until its editor exists (MFC-1246), so Settings doesn't show it.
    /// </summary>
    public static readonly IntegerSetting MaxVideoFrames = new(
        "processing.maxVideoFrames",
        SettingScope.App,
        SettingCategories.Processing,
        "Setting_MaxVideoFrames",
        DefaultMaxVideoFrames,
        NoVideoFrameLimit,
        LargestMaxVideoFrames)
    {
        HelpKey = "Setting_MaxVideoFrames_Help",
        Order = 225,
        Validator = value => value is NoVideoFrameLimit or >= SmallestMaxVideoFrames
            ? null
            : new SettingValidationError("SettingError_Range", SmallestMaxVideoFrames, LargestMaxVideoFrames),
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
