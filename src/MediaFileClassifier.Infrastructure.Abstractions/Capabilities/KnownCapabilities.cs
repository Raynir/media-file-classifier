namespace MediaFileClassifier.Infrastructure.Abstractions.Capabilities;

/// <summary>
/// Capabilities of the platform and the native dependencies (E01-S07, E01-S08). Other Stories define their own
/// <see cref="CapabilityDefinition"/> next to the <see cref="ICapabilityContributor"/> that sets it, and add a
/// <c>Capability_&lt;Name&gt;</c> string to the UI resources.
/// </summary>
public static class KnownCapabilities
{
    /// <summary>
    /// Showing a file in the platform's file manager.
    /// </summary>
    public static readonly CapabilityDefinition RevealInFileExplorer = new("platform.reveal-in-file-explorer", "RevealInFileExplorer");

    /// <summary>
    /// Decoding TIFF pictures (E03-S08-T04).
    /// </summary>
    public static readonly CapabilityDefinition TiffImages = new("media.format.tiff", "TiffImages");

    /// <summary>
    /// Reading the embedded pictures of RAW camera files (E03-S08-T05).
    /// </summary>
    public static readonly CapabilityDefinition RawImages = new("media.format.raw", "RawImages");

    /// <summary>
    /// Decoding HEIC and HEIF pictures (E03-S08-T01). Needs the operating system's codec (D1030).
    /// </summary>
    public static readonly CapabilityDefinition HeicImages = new("media.format.heic", "HeicImages");

    /// <summary>
    /// Decoding AVIF pictures (E03-S08-T02). Needs the operating system's codec (D1030).
    /// </summary>
    public static readonly CapabilityDefinition AvifImages = new("media.format.avif", "AvifImages");

    /// <summary>
    /// Reading video metadata and frames, and extracting audio for transcription. Needs FFmpeg.
    /// </summary>
    public static readonly CapabilityDefinition VideoAnalysis = new("media.video-analysis", "VideoAnalysis");

    /// <summary>
    /// In-app video playback in the preview (E14-S06, D070), which needs LibVLC. Without it, video opens in the OS
    /// default app (D026).
    /// </summary>
    public static readonly CapabilityDefinition VideoPlayback = new("media.video-playback", "VideoPlayback");

    /// <summary>
    /// Telling whether the computer runs on battery (E05-S06-T01).
    /// </summary>
    public static readonly CapabilityDefinition PowerStatus = new("platform.power-status", "PowerStatus");

    /// <summary>
    /// Telling how long the user hasn't used the computer (E05-S06-T01).
    /// </summary>
    public static readonly CapabilityDefinition UserActivity = new("platform.user-activity", "UserActivity");

    /// <summary>
    /// Telling whether an app is in full screen (E05-S06-T04).
    /// </summary>
    public static readonly CapabilityDefinition FullScreen = new("platform.full-screen", "FullScreen");
}
