namespace MediaFileClassifier.UseCases.Collections.SetCollectionCover;

/// <summary>
/// Keeps the clean-up of unused cover files from deleting an image that was just stored and isn't yet in the database.
/// </summary>
internal static class CoverGate
{
    /// <summary>
    /// Gets the lock: held while storing and assigning a cover, and while deleting unused ones.
    /// </summary>
    public static SemaphoreSlim Lock { get; } = new(1, 1);
}
