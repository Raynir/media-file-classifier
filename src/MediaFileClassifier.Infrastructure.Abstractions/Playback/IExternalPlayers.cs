using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;

namespace MediaFileClassifier.Infrastructure.Abstractions.Playback;

/// <summary>
/// The video players installed on this computer, and starting one at a time in a video (E14-S10). A platform without
/// external players registers none.
/// </summary>
public interface IExternalPlayers
{
    /// <summary>
    /// Looks for a player the app knows. It reads the disk, so call it when it is needed, never at app start.
    /// </summary>
    /// <param name="kind">The player. The default app and a custom player are never found.</param>
    /// <returns>The program's full path, or <see langword="null"/>.</returns>
    string? Find(VideoPlayerKind kind);

    /// <summary>
    /// Tells whether a chosen program is still there.
    /// </summary>
    /// <param name="programPath">The program.</param>
    /// <returns><see langword="true"/> when it is a program file that exists.</returns>
    bool Exists(string programPath);

    /// <summary>
    /// Starts a player on a video. The program is started directly, never through a shell.
    /// </summary>
    /// <param name="launch">What to start.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Whether it started. That it went to the time can't be told.</returns>
    /// <exception cref="FileNotFoundException">The video doesn't exist.</exception>
    Task<ExternalPlayerStart> StartAsync(ExternalPlayerLaunch launch, CancellationToken cancellationToken = default);
}

/// <summary>
/// One start of an external player.
/// </summary>
/// <param name="ProgramPath">The program's full path.</param>
/// <param name="Arguments">Its argument template, see <see cref="ExternalPlayerTemplate"/>.</param>
/// <param name="Video">The video to open.</param>
/// <param name="Start">Where to start.</param>
public sealed record ExternalPlayerLaunch(string ProgramPath, string Arguments, FileLocation Video, TimeSpan Start);

/// <summary>
/// How starting an external player ended.
/// </summary>
public enum ExternalPlayerStart
{
    /// <summary>The program runs.</summary>
    Started,

    /// <summary>The program isn't there.</summary>
    ProgramNotFound,

    /// <summary>It isn't a program, its arguments aren't valid, or Windows refused to start it.</summary>
    CouldNotStart,
}
