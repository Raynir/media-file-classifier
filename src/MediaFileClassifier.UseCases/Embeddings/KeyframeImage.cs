using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Frames;

namespace MediaFileClassifier.UseCases.Embeddings;

/// <summary>
/// A stored keyframe and the frame it was made from, whose pixels are read when needed.
/// </summary>
/// <param name="Keyframe">The keyframe row.</param>
/// <param name="Frame">The sampled frame.</param>
public sealed record KeyframeImage(Keyframe Keyframe, SampledFrame Frame)
{
    /// <summary>
    /// Reads the picture. Each call may read a file, so don't keep the pictures of many keyframes (MFC-1244).
    /// </summary>
    /// <returns>The picture.</returns>
    public AiImage ReadImage() => Frame.ReadImage();
}
