using System.Collections;
using MediaFileClassifier.Infrastructure.Abstractions.AI;

namespace MediaFileClassifier.UseCases.Embeddings;

/// <summary>
/// The pictures of keyframes, each read when it's asked for, so a provider that goes through them in batches holds only
/// one batch in memory (MFC-1244).
/// </summary>
/// <param name="frames">The keyframes.</param>
internal sealed class KeyframePictures(IReadOnlyList<KeyframeImage> frames) : IReadOnlyList<AiImage>
{
    /// <inheritdoc />
    public int Count => frames.Count;

    /// <inheritdoc />
    public AiImage this[int index] => frames[index].ReadImage();

    /// <inheritdoc />
    public IEnumerator<AiImage> GetEnumerator() => frames.Select(frame => frame.ReadImage()).GetEnumerator();

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
