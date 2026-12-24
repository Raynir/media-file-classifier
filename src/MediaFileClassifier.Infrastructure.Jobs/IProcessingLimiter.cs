using MediaFileClassifier.Infrastructure.Abstractions.Jobs;

namespace MediaFileClassifier.Infrastructure.Jobs;

/// <summary>
/// Decides the processing level for the <see cref="JobSystem"/>, which starts and stops it with the library.
/// </summary>
public interface IProcessingLimiter : IProcessingLimits
{
    /// <summary>
    /// Raised, on any thread, when the computer woke from sleep while a library is open.
    /// </summary>
    event EventHandler? Resumed;

    /// <summary>
    /// Starts watching, when a library opens. The state is right when it returns.
    /// </summary>
    void Start();

    /// <summary>
    /// Stops watching, when the library closes. The limits aren't ignored any more afterwards.
    /// </summary>
    void Stop();
}
