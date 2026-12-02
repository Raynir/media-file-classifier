namespace MediaFileClassifier.Infrastructure.Abstractions.Review;

/// <summary>
/// How far review has come in a scope (E08-S01), e.g. "1,240 of 3,000 reviewed".
/// </summary>
/// <param name="Reviewed">Indexed items that are reviewed.</param>
/// <param name="Pending">Items in the review queue.</param>
public sealed record ReviewProgress(int Reviewed, int Pending)
{
    /// <summary>
    /// Gets the items to review in total: reviewed plus pending.
    /// </summary>
    public int Total => Reviewed + Pending;
}
