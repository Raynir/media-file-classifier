using System.Globalization;
using Xunit;

namespace MediaFileClassifier.Testing.Timing;

/// <summary>
/// The one way a test waits for something that happens on another thread (MFC-1127, D740): poll a condition until it
/// holds, with a generous timeout, and fail with the state last observed. A test never sleeps to "let things happen".
/// </summary>
/// <remarks>
/// <para>
/// The timeout is a budget for a healthy run, not a speed check: <see cref="DefaultTimeout"/> locally, and every timeout
/// (also one a test passes) is multiplied by <see cref="CiMultiplier"/> when the <c>CI</c> environment variable is
/// <c>true</c>, because the CI runner is several times slower. A wait that times out has found a bug or a hang.
/// </para>
/// <para>
/// The poll step starts at 1 ms and doubles up to 50 ms, so a quick condition costs almost nothing and a slow one
/// doesn't spin; with <c>restartOnChange</c> a change of the value starts it at 1 ms again. The condition and the probe run on the waiting thread's context (a single-threaded test stays on its thread); they must not block (no <c>.Result</c>), so
/// use the async overload for anything that queries a store. A wait stops when the current test is cancelled.
/// </para>
/// </remarks>
public static class TestWait
{
    /// <summary>
    /// How much longer every timeout is when the <c>CI</c> environment variable is <c>true</c>.
    /// </summary>
    public const int CiMultiplier = 3;

    private static readonly TimeSpan FirstPollStep = TimeSpan.FromMilliseconds(1);
    private static readonly TimeSpan LongestPollStep = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// Returns a task that never completes by itself and ends (as canceled) only when <paramref name="token"/> is
    /// canceled: a fake's "hangs until cancelled" step. It arms no timer, so it replaces <c>Task.Delay(Timeout.Infinite, token)</c>,
    /// which the banned-API analyzer rejects (D746).
    /// </summary>
    /// <param name="token">The token whose cancellation ends the wait.</param>
    /// <returns>A task that stays pending until the token is canceled.</returns>
    public static Task NeverAsync(CancellationToken token) => new TaskCompletionSource().Task.WaitAsync(token);

    /// <summary>
    /// Gets the timeout of a wait that names none, before the CI multiplier: 30 seconds.
    /// </summary>
    public static TimeSpan DefaultTimeout { get; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets a value indicating whether the tests run on CI (the <c>CI</c> environment variable is <c>true</c>, as GitHub
    /// Actions sets it).
    /// </summary>
    public static bool OnCi => string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Returns the timeout a wait really uses: <paramref name="timeout"/>, times <see cref="CiMultiplier"/> on CI.
    /// </summary>
    /// <param name="timeout">The local timeout.</param>
    /// <returns>The timeout for this machine.</returns>
    public static TimeSpan Scale(TimeSpan timeout) => OnCi && timeout < TimeSpan.MaxValue / CiMultiplier ? timeout * CiMultiplier : timeout;

    /// <summary>
    /// Waits until <paramref name="condition"/> holds.
    /// </summary>
    /// <param name="condition">A quick, non-blocking check of in-memory state, e.g. <c>() => handler.Started</c>.</param>
    /// <param name="describe">What the test waits for and what it sees now; called only when the wait times out, so it
    /// reports the last state, e.g. <c>() => $"2 calls, saw {calls.Count}"</c>.</param>
    /// <param name="timeout">The timeout before the CI multiplier; <see cref="DefaultTimeout"/> when null.</param>
    /// <returns>A task that completes when the condition holds.</returns>
    /// <exception cref="TimeoutException">The condition didn't hold within the timeout.</exception>
    public static Task UntilAsync(Func<bool> condition, Func<string> describe, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(describe);
        return UntilAsync(_ => Task.FromResult(condition()), held => held, _ => describe(), timeout, restartOnChange: false);
    }

    /// <summary>
    /// Probes a value until it satisfies <paramref name="until"/>, and returns that value.
    /// </summary>
    /// <typeparam name="T">The probed value.</typeparam>
    /// <param name="probe">Reads the current value, e.g. <c>token => jobs.GetJobAsync(id, token)</c>.</param>
    /// <param name="until">Whether the value is the one the test waits for.</param>
    /// <param name="describe">Describes the last value read, called only when the wait times out, e.g.
    /// <c>job => $"the job to be Paused; it's {job.State}"</c>.</param>
    /// <param name="timeout">The timeout before the CI multiplier; <see cref="DefaultTimeout"/> when null.</param>
    /// <param name="restartOnChange">When true, the timeout counts from the last time the probed value changed
    /// (<see cref="EqualityComparer{T}.Default"/>), so a slow but moving process (a queue draining) doesn't time out,
    /// and only a stall does. Probe a value type or record then; a new list each time is always "changed".</param>
    /// <param name="timeProvider">The clock of the timeout and the poll steps; the real one when null. Only the tests of
    /// this class pass one: a wait on a <see cref="ManualClock"/> ends only when another thread or task advances it.</param>
    /// <returns>The first value that satisfied <paramref name="until"/>.</returns>
    /// <exception cref="TimeoutException">No value satisfied it within the timeout.</exception>
    public static async Task<T> UntilAsync<T>(
        Func<CancellationToken, Task<T>> probe,
        Func<T, bool> until,
        Func<T, string> describe,
        TimeSpan? timeout = null,
        bool restartOnChange = false,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(until);
        ArgumentNullException.ThrowIfNull(describe);

        var token = TestContext.Current.CancellationToken;
        var limit = Scale(timeout ?? DefaultTimeout);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(limit, TimeSpan.Zero, nameof(timeout));
#pragma warning disable RS0030 // The wait itself runs on the real clock by design (D740).
        var clock = timeProvider ?? TimeProvider.System;
#pragma warning restore RS0030
        var startedAt = clock.GetTimestamp();
        var changedAt = startedAt;
        var step = FirstPollStep;
        var probed = false;
        T last = default!;
        while (true)
        {
            // The limit also stops a probe or a delay that is still running, so a hung probe fails with a description.
            var remaining = limit - clock.GetElapsedTime(changedAt);
            using var expiry = new CancellationTokenSource(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, clock);
            using var limitSource = CancellationTokenSource.CreateLinkedTokenSource(token, expiry.Token);
            try
            {
                var value = await probe(limitSource.Token);
                if (until(value))
                {
                    return value;
                }

                if (restartOnChange && (!probed || !EqualityComparer<T>.Default.Equals(value, last)))
                {
                    // Moving: count the timeout from now, and look again soon.
                    changedAt = clock.GetTimestamp();
                    step = FirstPollStep;
                }

                probed = true;
                last = value;
                if (clock.GetElapsedTime(changedAt) >= limit)
                {
                    throw TimedOut(describe(value));
                }

                await Task.Delay(step, clock, limitSource.Token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw TimedOut(probed ? describe(last) : "(no value was read)");
            }

            step = step * 2 < LongestPollStep ? step * 2 : LongestPollStep;

            TimeoutException TimedOut(string what) => new(string.Format(
                CultureInfo.InvariantCulture,
                "Timed out after {0:0.#} s{1} waiting for {2}",
                (restartOnChange ? clock.GetElapsedTime(startedAt) : limit).TotalSeconds,
                restartOnChange ? string.Format(CultureInfo.InvariantCulture, " ({0:0.#} s without a change)", limit.TotalSeconds) : string.Empty,
                what));
        }
    }
}
