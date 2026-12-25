namespace MediaFileClassifier.Ui.Processing;

/// <summary>
/// What a polite live region announces: a change of reason, and at most once a minute, so a level that goes
/// back and forth doesn't keep interrupting a screen reader.
/// </summary>
/// <param name="clock">Time.</param>
/// <param name="post">Runs an action on the UI thread.</param>
/// <param name="announce">Shows the text in the live region.</param>
public sealed class ThrottledAnnouncement(TimeProvider clock, Action<Action> post, Action<string?> announce) : IDisposable
{
    /// <summary>
    /// The shortest time between two announcements.
    /// </summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private DateTimeOffset? last;
    private string? announced;
    private string? pending;
    private ITimer? timer;

    /// <summary>
    /// Sets what there is to say now.
    /// </summary>
    /// <param name="text">The text, or <see langword="null"/> when there is nothing to say.</param>
    public void Set(string? text)
    {
        pending = text;
        if (text == announced)
        {
            timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return;
        }

        var wait = last is { } at ? at + Interval - clock.GetUtcNow() : TimeSpan.Zero;
        if (text is null || wait <= TimeSpan.Zero)
        {
            Publish();
            return;
        }

        timer ??= clock.CreateTimer(_ => post(Publish), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        timer.Change(wait, Timeout.InfiniteTimeSpan);
    }

    /// <inheritdoc />
    public void Dispose() => timer?.Dispose();

    private void Publish()
    {
        if (pending == announced)
        {
            return;
        }

        announced = pending;
        if (pending is not null)
        {
            last = clock.GetUtcNow();
        }

        announce(pending);
    }
}
