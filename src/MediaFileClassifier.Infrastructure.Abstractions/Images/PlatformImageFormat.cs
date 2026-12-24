namespace MediaFileClassifier.Infrastructure.Abstractions.Images;

/// <summary>
/// The picture formats that the operating system decodes (D1030), because the app ships no decoder for them.
/// </summary>
public enum PlatformImageFormat
{
    /// <summary>
    /// HEIC and HEIF, coded with HEVC.
    /// </summary>
    Heic,

    /// <summary>
    /// AVIF, coded with AV1.
    /// </summary>
    Avif,
}
