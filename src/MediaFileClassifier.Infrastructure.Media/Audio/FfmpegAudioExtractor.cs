using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Audio;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Media.Metadata;
using MediaFileClassifier.Infrastructure.Media.Video;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.Media.Audio;

/// <summary>
/// Reads the first audio track of a video with the local FFmpeg (D068) as 16 kHz mono 16-bit PCM on its standard
/// output, and hands it over in overlapping windows of float samples (E06-S09-T01). Nothing is written to disk unless
/// the file has no local path (then <see cref="LocalMediaFile"/> copies it, as for frame sampling).
/// </summary>
/// <param name="capabilities">Tells whether FFmpeg was found at startup.</param>
/// <param name="locator">Finds <c>ffmpeg</c>.</param>
/// <param name="logger">Logger.</param>
public sealed partial class FfmpegAudioExtractor(
    ICapabilityService capabilities,
    FfprobeLocator locator,
    ILogger<FfmpegAudioExtractor> logger) : IAudioExtractor
{
    private const int ReadBufferSize = 64 * 1024;
    private const int MaxDetailLength = 500;

    // What FFmpeg writes when the file opens but has no audio track to map ("-map 0:a:0?"), FFmpeg 6 and 7.
    private static readonly string[] NoStreamMessages =
    [
        "does not contain any stream",
        "Error opening output file",
        "Error opening output files",
    ];

    /// <inheritdoc />
    public async Task<AudioExtraction> ExtractAsync(
        MediaContent content,
        TechnicalMetadata? metadata,
        AudioExtractionOptions options,
        Func<AudioWindow, CancellationToken, Task> onWindow,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(onWindow);
        options.Validate();
        if (metadata?.HasAudio == false)
        {
            return AudioExtraction.NoAudio;
        }

        var folder = capabilities.Get(KnownCapabilities.VideoAnalysis).IsAvailable ? locator.FindFfmpegFolder() : null;
        if (folder is null)
        {
            return AudioExtraction.FfmpegUnavailable;
        }

        var callback = new CallbackGuard(onWindow);
        try
        {
            await using var file = await LocalMediaFile.CreateAsync(content, cancellationToken).ConfigureAwait(false);
            return await RunAsync(folder, file.Path, options, callback, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!callback.Failed && (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
        {
            LogFailed(logger, content.ItemId.Value, ex);
            return AudioExtraction.Failed(ex.Message);
        }
    }

    /// <summary>
    /// Builds FFmpeg's arguments: decode only the first audio track (none is not an error yet), down-mix to mono,
    /// resample to 16 kHz, and write raw little-endian 16-bit samples to the pipe.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <returns>The arguments.</returns>
    internal static IReadOnlyList<string> BuildArguments(string path) =>
    [
        "-nostdin", "-hide_banner", "-loglevel", "error",
        "-i", path,
        "-map", "0:a:0?", "-vn", "-sn", "-dn",
        "-ac", "1", "-ar", AudioFormat.SampleRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "-acodec", "pcm_s16le", "-f", "s16le", "pipe:1",
    ];

    /// <summary>
    /// Tells whether FFmpeg's error output only says the file has no audio track to write.
    /// </summary>
    /// <param name="errorOutput">FFmpeg's standard error.</param>
    /// <returns><see langword="true"/> for a file without audio; <see langword="false"/> when another error shows.</returns>
    internal static bool SaysNoAudioStream(string errorOutput)
    {
        var lines = errorOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Any(line => line.Contains(NoStreamMessages[0], StringComparison.Ordinal))
            && lines.All(line => NoStreamMessages.Any(message => line.Contains(message, StringComparison.Ordinal)));
    }

    private static async Task<AudioExtraction> RunAsync(
        string folder, string path, AudioExtractionOptions options, CallbackGuard callback, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(Path.Combine(folder, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in BuildArguments(path))
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("FFmpeg didn't start.");

        // A blocked pipe read can't be cancelled, so cancelling and the stall timer stop FFmpeg, which closes the pipe.
        using var stall = new CancellationTokenSource();
        using var onCancel = cancellationToken.Register(() => Kill(process));
        using var onStall = stall.Token.Register(() => Kill(process));
        var errorOutput = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var windows = new WindowWriter(options, callback);
        try
        {
            var stdout = process.StandardOutput.BaseStream;
            var bytes = new byte[ReadBufferSize + 1];
            var carried = 0;
            while (true)
            {
                stall.CancelAfter(options.StallTimeout);
                var read = await stdout.ReadAsync(bytes.AsMemory(carried, ReadBufferSize), CancellationToken.None).ConfigureAwait(false);
                stall.CancelAfter(Timeout.InfiniteTimeSpan);
                if (read == 0 || stall.IsCancellationRequested)
                {
                    break;
                }

                var total = carried + read;
                var whole = total & ~1;
                await windows.AppendAsync(bytes.AsMemory(0, whole), cancellationToken).ConfigureAwait(false);
                carried = total - whole;
                if (carried == 1)
                {
                    bytes[0] = bytes[whole];
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            var errors = await errorOutput.ConfigureAwait(false);
            if (stall.IsCancellationRequested)
            {
                return AudioExtraction.Failed($"FFmpeg wrote no audio for {options.StallTimeout.TotalSeconds:0} s.");
            }

            if (windows.TotalSamples == 0)
            {
                return process.ExitCode == 0 || SaysNoAudioStream(errors)
                    ? AudioExtraction.NoAudio
                    : AudioExtraction.Failed(Shorten(errors, process.ExitCode));
            }

            await windows.FlushAsync(cancellationToken).ConfigureAwait(false);

            // A damaged tail after readable audio keeps what was read, with FFmpeg's complaint as the detail.
            return new AudioExtraction(
                AudioExtractionStatus.Extracted,
                AudioFormat.ToTime(windows.TotalSamples),
                process.ExitCode == 0 ? null : Shorten(errors, process.ExitCode));
        }
        finally
        {
            Kill(process);
            try
            {
                // Observe the error reader, which fails when FFmpeg was stopped early.
                await errorOutput.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // Nothing to report: the run already ended another way.
            }
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                // The whole tree: package-manager shims (Chocolatey, Scoop) start the real ffmpeg as a child that holds the pipes.
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or AggregateException)
        {
            // It has exited meanwhile, or was never started.
        }
    }

    private static string Shorten(string errors, int exitCode)
    {
        var text = errors.Trim();
        if (text.Length == 0)
        {
            return $"FFmpeg exited with code {exitCode}.";
        }

        return text.Length <= MaxDetailLength ? text : text[^MaxDetailLength..];
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading the audio of item {ItemId} failed")]
    private static partial void LogFailed(ILogger logger, Guid itemId, Exception exception);

    /// <summary>
    /// Calls the caller's window handler and remembers whether it threw, so its exception isn't taken for FFmpeg's.
    /// </summary>
    private sealed class CallbackGuard(Func<AudioWindow, CancellationToken, Task> onWindow)
    {
        public bool Failed { get; private set; }

        public async Task InvokeAsync(AudioWindow window, CancellationToken cancellationToken)
        {
            try
            {
                await onWindow(window, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Failed = true;
                ExceptionDispatchInfo.Throw(ex);
            }
        }
    }

    /// <summary>
    /// Collects samples into one reused window buffer. A full window is handed over only when the next sample arrives,
    /// so the last window is always marked last and never holds only the overlap.
    /// </summary>
    private sealed class WindowWriter
    {
        private readonly CallbackGuard callback;
        private readonly float[] buffer;
        private readonly int overlap;
        private int filled;
        private long windowStart;
        private int index;

        public WindowWriter(AudioExtractionOptions options, CallbackGuard callback)
        {
            this.callback = callback;
            buffer = new float[checked((int)AudioFormat.ToSamples(options.WindowLength))];
            overlap = (int)AudioFormat.ToSamples(options.Overlap);
        }

        public long TotalSamples { get; private set; }

        public async Task AppendAsync(ReadOnlyMemory<byte> pcm, CancellationToken cancellationToken)
        {
            var offset = 0;
            while (offset < pcm.Length)
            {
                if (filled == buffer.Length)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await EmitAsync(isLast: false, cancellationToken).ConfigureAwait(false);
                    Array.Copy(buffer, buffer.Length - overlap, buffer, 0, overlap);
                    windowStart += buffer.Length - overlap;
                    filled = overlap;
                }

                var count = Math.Min(buffer.Length - filled, (pcm.Length - offset) / 2);
                Convert(pcm.Span.Slice(offset, count * 2), buffer.AsSpan(filled, count));
                filled += count;
                offset += count * 2;
                TotalSamples += count;
            }
        }

        public Task FlushAsync(CancellationToken cancellationToken) => EmitAsync(isLast: true, cancellationToken);

        private static void Convert(ReadOnlySpan<byte> pcm, Span<float> samples)
        {
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] = BinaryPrimitives.ReadInt16LittleEndian(pcm[(i * 2)..]) / 32768f;
            }
        }

        private Task EmitAsync(bool isLast, CancellationToken cancellationToken) =>
            callback.InvokeAsync(new AudioWindow(index++, AudioFormat.ToTime(windowStart), buffer.AsMemory(0, filled), isLast), cancellationToken);
    }
}
