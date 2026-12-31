namespace MediaFileClassifier.Desktop.Platform;

/// <summary>
/// Keeps the screen on while anyone holds it. Windows keeps the request per thread, so use it on the UI thread only.
/// </summary>
/// <param name="setState">Sets the thread's execution state.</param>
internal sealed class ScreenKeeper(Action<uint> setState)
{
    /// <summary><c>ES_CONTINUOUS</c>: the state holds until the next call.</summary>
    internal const uint Continuous = 0x80000000;

    /// <summary><c>ES_CONTINUOUS | ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED</c>.</summary>
    internal const uint Awake = Continuous | 0x00000002 | 0x00000001;

    private int holds;

    /// <summary>
    /// Keeps the screen on until the result is disposed.
    /// </summary>
    /// <returns>The hold.</returns>
    public IDisposable Hold()
    {
        if (holds++ == 0)
        {
            setState(Awake);
        }

        return new Holding(this);
    }

    private void Release()
    {
        if (--holds == 0)
        {
            setState(Continuous);
        }
    }

    private sealed class Holding(ScreenKeeper owner) : IDisposable
    {
        private ScreenKeeper? owner = owner;

        public void Dispose()
        {
            owner?.Release();
            owner = null;
        }
    }
}
