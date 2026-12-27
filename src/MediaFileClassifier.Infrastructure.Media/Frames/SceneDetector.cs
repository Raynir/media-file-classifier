using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using MediaFileClassifier.Infrastructure.Abstractions.Frames;

namespace MediaFileClassifier.Infrastructure.Media.Frames;

/// <summary>
/// Finds the scene changes of a video with FFmpeg's scene filter (E06-S13). Videos up to
/// <see cref="FrameSamplingOptions.FullSceneDetectionLimit"/> are decoded completely; longer ones only by their codec
/// keyframes, which is several times faster but can miss changes.
/// </summary>
internal static class SceneDetector
{
    // The full pass of a longer video gets its time limit once per started slice of this length.
    private static readonly TimeSpan TimeoutSlice = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Finds where new scenes start.
    /// </summary>
    /// <param name="ffmpegFolder">Folder with the <c>ffmpeg</c> executable.</param>
    /// <param name="path">The video file.</param>
    /// <param name="duration">The video's duration.</param>
    /// <param name="options">The options.</param>
    /// <param name="cancellationToken">Cancellation token. Cancelling stops FFmpeg.</param>
    /// <returns>The starts of the second and later scenes, as FFmpeg reported them.</returns>
    /// <exception cref="TimeoutException">FFmpeg took too long.</exception>
    /// <exception cref="InvalidOperationException">FFmpeg failed.</exception>
    public static async Task<IReadOnlyList<TimeSpan>> FindCutsAsync(
        string ffmpegFolder, string path, TimeSpan duration, FrameSamplingOptions options, CancellationToken cancellationToken)
    {
        var full = duration <= options.FullSceneDetectionLimit;
        var output = await RunAsync(ffmpegFolder, BuildArguments(path, full, options.SceneThreshold), TimeLimit(duration, options), cancellationToken).ConfigureAwait(false);
        return ParseCuts(output);
    }

    /// <summary>
    /// Gets how long FFmpeg may take: <see cref="FrameSamplingOptions.SceneDetectionTimeout"/>, and in a full pass that
    /// much per started 10 minutes of video, so raising the full-pass limit doesn't just make long videos time out.
    /// </summary>
    /// <param name="duration">The video's duration.</param>
    /// <param name="options">The options.</param>
    /// <returns>The time limit.</returns>
    internal static TimeSpan TimeLimit(TimeSpan duration, FrameSamplingOptions options) =>
        duration <= options.FullSceneDetectionLimit
            ? options.SceneDetectionTimeout * Math.Max(1, Math.Ceiling(duration / TimeoutSlice))
            : options.SceneDetectionTimeout;

    /// <summary>
    /// Builds FFmpeg's arguments: decode the video small, keep the frames that start a scene, and print their times.
    /// </summary>
    /// <param name="path">The video file.</param>
    /// <param name="full">Whether to decode every frame, not only the codec keyframes.</param>
    /// <param name="threshold">The scene score, from 0 to 1, above which a frame starts a new scene.</param>
    /// <returns>The arguments.</returns>
    internal static IReadOnlyList<string> BuildArguments(string path, bool full, double threshold) =>
    [
        "-nostdin", "-hide_banner", "-loglevel", "error",
        .. full ? Array.Empty<string>() : ["-skip_frame", "nokey"],
        "-i", path,
        "-an", "-sn", "-dn",
        "-vf", string.Create(CultureInfo.InvariantCulture, $"scale=320:-2:flags=fast_bilinear,select='gt(scene,{threshold})',metadata=print:file=-"),
        "-f", "null", "-",
    ];

    /// <summary>
    /// Reads the frame times from the metadata filter's output.
    /// </summary>
    /// <param name="output">Lines such as <c>frame:0 pts:512 pts_time:5.2</c>, each followed by the frame's score.</param>
    /// <returns>The times, in order.</returns>
    internal static IReadOnlyList<TimeSpan> ParseCuts(string output)
    {
        const string Key = "pts_time:";
        var cuts = new List<TimeSpan>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var start = line.IndexOf(Key, StringComparison.Ordinal);
            if (start >= 0 && double.TryParse(line.AsSpan(start + Key.Length), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && double.IsFinite(seconds))
            {
                cuts.Add(TimeSpan.FromSeconds(seconds));
            }
        }

        return cuts;
    }

    /// <summary>
    /// Runs FFmpeg to its end and returns what it wrote. When this returns or throws, FFmpeg has been stopped.
    /// </summary>
    /// <param name="ffmpegFolder">Folder with the <c>ffmpeg</c> executable.</param>
    /// <param name="arguments">The arguments.</param>
    /// <param name="timeLimit">How long it may take.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The standard output.</returns>
    internal static async Task<string> RunAsync(string ffmpegFolder, IReadOnlyList<string> arguments, TimeSpan timeLimit, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var startInfo = new ProcessStartInfo(Path.Combine(ffmpegFolder, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg"), arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("FFmpeg didn't start.");
        LowerPriority(process);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeLimit);

        // The pipes are read to their end whatever happens: they close when FFmpeg exits or is stopped.
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var finished = Task.WhenAll(output, errors, process.WaitForExitAsync(CancellationToken.None));
        try
        {
            await finished.WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await StopAsync(process, finished).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException(string.Create(CultureInfo.InvariantCulture, $"Scene detection took longer than {timeLimit.TotalSeconds:0} s."));
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"FFmpeg exited with code {process.ExitCode}: {(await errors.ConfigureAwait(false)).Trim()}");
        }

        return await output.ConfigureAwait(false);
    }

    // Decoding keeps every core busy, for up to minutes in a long video, so the user's programs go first. A child that a
    // package-manager shim starts afterwards inherits the priority.
    private static void LowerPriority(Process process)
    {
        try
        {
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // It has exited already, or the system doesn't allow it.
        }
    }

    // Waits for the exit too, so the file is free again when the caller deletes its temporary copy.
    private static async Task StopAsync(Process process, Task finished)
    {
        try
        {
            // The whole tree: package-manager shims (Chocolatey, Scoop) start the real ffmpeg as a child that holds the pipes.
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException)
        {
            // It has exited meanwhile.
        }

        await finished.WaitAsync(ExitTimeout, CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
