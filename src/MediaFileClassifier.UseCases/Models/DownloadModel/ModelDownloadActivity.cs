namespace MediaFileClassifier.UseCases.Models.DownloadModel;

/// <summary>
/// Counts the model downloads under way, so an update restart can tell that work would be interrupted (E19-S05-T02,
/// D839). An interrupted model download resumes later (D835), but it still counts as a running job.
/// </summary>
public sealed class ModelDownloadActivity
{
    private int running;

    /// <summary>
    /// Gets how many model downloads are under way.
    /// </summary>
    public int Running => Volatile.Read(ref running);

    /// <summary>
    /// Counts a download until the result is disposed.
    /// </summary>
    /// <returns>Ends the download's count when disposed.</returns>
    public IDisposable Begin()
    {
        Interlocked.Increment(ref running);
        return new End(this);
    }

    private sealed class End(ModelDownloadActivity owner) : IDisposable
    {
        private int done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref done, 1) == 0)
            {
                Interlocked.Decrement(ref owner.running);
            }
        }
    }
}
