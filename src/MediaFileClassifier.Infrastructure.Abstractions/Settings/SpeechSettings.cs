namespace MediaFileClassifier.Infrastructure.Abstractions.Settings;

/// <summary>
/// The speech recognition settings (E06-S09-T05). They're app settings, because the models are downloaded once per
/// user. The model settings section edits them itself, so they aren't registered as generated controls.
/// </summary>
public static class SpeechSettings
{
    /// <summary>
    /// The model ID of the Whisper size in use, e.g. <c>whisper-small</c>, or empty when none was chosen yet. The first
    /// size that gets installed is chosen automatically; a size that is chosen but isn't installed means no
    /// transcription (D891: no silent switch).
    /// </summary>
    public static readonly TextSetting Model = new(
        "ai.speechModel", SettingScope.App, SettingCategories.AiModels, "Speech_Model", string.Empty);
}
