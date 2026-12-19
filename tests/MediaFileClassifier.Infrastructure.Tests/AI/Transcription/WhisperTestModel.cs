using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Audio;
using MediaFileClassifier.Infrastructure.AI.Onnx;
using MediaFileClassifier.Infrastructure.AI.Transcription;
using MediaFileClassifier.Testing.Timing;

namespace MediaFileClassifier.Infrastructure.Tests.AI.Transcription;

/// <summary>
/// Finds a Whisper model for the tests that run the real model. The models aren't in Git: put a multilingual ggml file
/// (e.g. <c>ggml-small.bin</c>, 466 MB, from https://huggingface.co/ggerganov/whisper.cpp) in <c>models/whisper</c> at
/// the repository root, or point <c>MFC_WHISPER_DIR</c> at its folder. <c>ggml-small.bin</c> is preferred, then any
/// other <c>ggml-*.bin</c> that isn't English-only. Without one those tests skip.
/// </summary>
internal static class WhisperTestModel
{
    private static readonly Lazy<string?> FilePath = new(FindFile);

    public static string RequireFile()
    {
        Assert.SkipWhen(FilePath.Value is null, "No Whisper model in models/whisper or MFC_WHISPER_DIR.");
        return FilePath.Value!;
    }

    /// <summary>
    /// Gets the bundled speech detector, shared by the tests (it holds no state between calls).
    /// </summary>
    public static SileroSpeechDetector SpeechDetector { get; } = new(SileroSpeechDetector.DefaultModelPath, Threads);

    public static WhisperTranscriptionProvider CreateProvider(string? path) => CreateProvider(path, SpeechDetector);

    public static WhisperTranscriptionProvider CreateProvider(string? path, ISpeechDetector speechDetector) => new(
        () => path is null ? null : new WhisperModelFile(path, new ModelIdentity(WhisperTranscriptionProvider.ProviderId, Path.GetFileNameWithoutExtension(path))),
        speechDetector,
        Threads,
        new ManualClock());

    private static int Threads() => OnnxSessionFactory.CpuThreadsPerSession(Environment.ProcessorCount, 1);

    private static string? FindFile()
    {
        if (Environment.GetEnvironmentVariable("MFC_WHISPER_DIR") is { Length: > 0 } configured)
        {
            return Pick(configured);
        }

        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Pick(Path.Combine(directory.FullName, "models", "whisper")) is { } file)
            {
                return file;
            }
        }

        return null;
    }

    private static string? Pick(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        var preferred = Path.Combine(directory, "ggml-small.bin");
        return File.Exists(preferred)
            ? preferred
            : Directory.EnumerateFiles(directory, "ggml-*.bin").Where(file => !file.EndsWith(".en.bin", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).FirstOrDefault();
    }
}
