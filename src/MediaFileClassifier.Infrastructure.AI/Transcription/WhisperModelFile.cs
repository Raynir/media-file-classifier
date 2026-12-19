using MediaFileClassifier.Infrastructure.Abstractions.AI;

namespace MediaFileClassifier.Infrastructure.AI.Transcription;

/// <summary>
/// An installed Whisper model: a ggml file (whisper.cpp format) and the identity stored with each transcript.
/// </summary>
/// <param name="Path">Full path of the <c>ggml-*.bin</c> file.</param>
/// <param name="Model">The model's identity, e.g. <c>native:whisper</c> / <c>whisper-small</c>.</param>
public sealed record WhisperModelFile(string Path, ModelIdentity Model);
