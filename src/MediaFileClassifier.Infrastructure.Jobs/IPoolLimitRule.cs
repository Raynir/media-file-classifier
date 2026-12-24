using MediaFileClassifier.Domain.Jobs;

namespace MediaFileClassifier.Infrastructure.Jobs;

/// <summary>
/// Lowers the pools' concurrency limits while something holds, e.g. while the computer runs on battery. The
/// <see cref="JobSystem"/> asks every registered rule and uses the lowest answer, so a new reason to slow down or stop
/// a pool, such as the time windows of MFC-618, is one more registered rule.
/// </summary>
public interface IPoolLimitRule
{
    /// <summary>
    /// Raised, on any thread and without holding a lock, when <see cref="GetLimit"/> may return other limits.
    /// </summary>
    event EventHandler? Changed;

    /// <summary>
    /// Starts watching, when a library opens. The limits are right when it returns.
    /// </summary>
    void Start();

    /// <summary>
    /// Stops watching, when the library closes.
    /// </summary>
    void Stop();

    /// <summary>
    /// Gets the limit of a pool now.
    /// </summary>
    /// <param name="pool">The pool.</param>
    /// <param name="configured">The user's limit from the settings, at least 1.</param>
    /// <returns>The limit, from 0 (nothing new starts) to <paramref name="configured"/>.</returns>
    int GetLimit(ResourcePool pool, int configured);
}
