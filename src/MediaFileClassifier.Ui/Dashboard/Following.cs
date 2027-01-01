namespace MediaFileClassifier.Ui.Dashboard;

/// <summary>
/// What an element follows, as one thing to stop following: for several sources, or an event that
/// <see cref="EventFollow"/> doesn't fit.
/// </summary>
/// <param name="stop">Unsubscribes.</param>
internal sealed class Following(Action stop) : IDisposable
{
    /// <inheritdoc />
    public void Dispose() => stop();
}
