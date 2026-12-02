namespace MediaFileClassifier.Ui.Review;

/// <summary>
/// The number of items waiting for review in the open library, as the Pending review entry last counted them
/// (E08-S01-T04). The command that opens the Review page reads it to say whether there is anything to review.
/// </summary>
public sealed class PendingReviewCount
{
    private int value;

    /// <summary>
    /// Occurs when <see cref="Value"/> changes.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Gets the last counted number of items waiting for review.
    /// </summary>
    public int Value => value;

    /// <summary>
    /// Sets the count, and raises <see cref="Changed"/> when it differs.
    /// </summary>
    /// <param name="count">The new count.</param>
    public void Set(int count)
    {
        if (Interlocked.Exchange(ref value, count) != count)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
