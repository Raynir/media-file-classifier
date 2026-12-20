namespace MediaFileClassifier.Infrastructure.Abstractions.AI.Models;

/// <summary>
/// What the app knows about the Whisper sizes of the catalogue (E06-S09-T05, D891): they're catalogue entries of
/// <see cref="ModelPurpose.Transcription"/>, one per size, each with a single tier.
/// </summary>
public static class SpeechModels
{
    /// <summary>
    /// The ID of the size that is recommended on a computer with enough memory.
    /// </summary>
    public const string RecommendedModelId = "whisper-small";

    /// <summary>
    /// The ID of the size that is recommended on a computer with little memory.
    /// </summary>
    public const string SmallMemoryModelId = "whisper-base";

    /// <summary>
    /// The memory below which <see cref="SmallMemoryModelId"/> is recommended, in bytes (8 GiB).
    /// </summary>
    public const long SmallMemoryBytes = 8L * 1024 * 1024 * 1024;

    /// <summary>
    /// Gets the size to recommend for a computer.
    /// </summary>
    /// <param name="totalMemoryBytes">The computer's physical memory, in bytes.</param>
    /// <returns>The model ID of the recommended size.</returns>
    public static string RecommendedFor(long totalMemoryBytes) => totalMemoryBytes < SmallMemoryBytes ? SmallMemoryModelId : RecommendedModelId;
}
