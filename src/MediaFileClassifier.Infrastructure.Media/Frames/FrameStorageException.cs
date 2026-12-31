namespace MediaFileClassifier.Infrastructure.Media.Frames;

/// <summary>
/// The temporary file of a video's frames can't be written: the disk is full, or the folder is missing or protected. It
/// says nothing about the video.
/// </summary>
/// <param name="message">The error.</param>
/// <param name="innerException">The cause.</param>
internal sealed class FrameStorageException(string message, Exception innerException) : Exception(message, innerException);
