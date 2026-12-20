namespace MediaFileClassifier.Domain.Transcripts;

/// <summary>
/// What a video's transcription found (E06-S09-T04). Stored, so the values never change.
/// </summary>
public enum TranscriptKind
{
    /// <summary>Speech was found and transcribed: the transcript has segments.</summary>
    Speech = 0,

    /// <summary>The video has audio, but no speech was found in it.</summary>
    NoSpeech = 1,

    /// <summary>The video has no audio track.</summary>
    NoAudio = 2,
}
