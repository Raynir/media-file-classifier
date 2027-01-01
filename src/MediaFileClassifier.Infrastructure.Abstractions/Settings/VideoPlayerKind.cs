namespace MediaFileClassifier.Infrastructure.Abstractions.Settings;

/// <summary>
/// The program "Open in player" opens a video in (D1376).
/// </summary>
public enum VideoPlayerKind
{
    /// <summary>The Windows default app, which can't be told a time: the time is copied instead (D026).</summary>
    Default,

    /// <summary>VLC.</summary>
    Vlc,

    /// <summary>mpv.</summary>
    Mpv,

    /// <summary>MPC-HC.</summary>
    Mpchc,

    /// <summary>A program and arguments the user gave.</summary>
    Custom,
}
