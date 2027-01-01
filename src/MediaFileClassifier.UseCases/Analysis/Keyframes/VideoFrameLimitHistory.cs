using System.Globalization;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;

namespace MediaFileClassifier.UseCases.Analysis.Keyframes;

/// <summary>
/// When the limit on frames per video was changed, so the videos analyzed under a lower limit can be told from the rest
/// (MFC-1246, D1387). Videos don't record the limit they were analyzed with.
/// </summary>
public sealed class VideoFrameLimitHistory
{
    private const int MostChanges = 100;

    /// <summary>
    /// The changes as <c>milliseconds:limit</c> pairs, oldest first. It isn't a setting the user sees.
    /// </summary>
    public static readonly TextSetting Changes = new(
        "processing.maxVideoFramesHistory", SettingScope.App, SettingCategories.Processing, "Setting_MaxVideoFrames", string.Empty);

    // A number typed key by key saves several limits; only the last one counts.
    private static readonly TimeSpan TypingWindow = TimeSpan.FromSeconds(10);

    private readonly ISettingsStore store;
    private readonly TimeProvider clock;

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoFrameLimitHistory"/> class. It records changes made from now on.
    /// </summary>
    /// <param name="store">The settings.</param>
    /// <param name="clock">The clock, or <see langword="null"/> for the system clock.</param>
    public VideoFrameLimitHistory(ISettingsStore store, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        this.store = store;
        this.clock = clock ?? TimeProvider.System;
        store.Changed += (_, e) =>
        {
            if (e.Setting == KeyframeSettings.MaxVideoFrames)
            {
                Record();
            }
        };
    }

    /// <summary>
    /// Gets a value indicating whether the limit was ever changed.
    /// </summary>
    public bool IsEmpty => Read().Count == 0;

    /// <summary>
    /// Gets the last number chosen as the limit, or <see langword="null"/> when none was.
    /// </summary>
    public int? LastNumber => Read()
        .Where(change => change.Limit != KeyframeSettings.NoVideoFrameLimit)
        .Select(change => (int?)change.Limit)
        .LastOrDefault();

    /// <summary>
    /// Gets the limit that applied at a time.
    /// </summary>
    /// <param name="time">The time.</param>
    /// <returns>The limit, as <see cref="VideoFrameLimit.Resolve"/> gives it.</returns>
    public int LimitAt(DateTimeOffset time)
    {
        var limit = KeyframeSettings.DefaultMaxVideoFrames;
        foreach (var change in Read().TakeWhile(change => change.At <= time.ToUnixTimeMilliseconds()))
        {
            limit = change.Limit;
        }

        return limit == KeyframeSettings.NoVideoFrameLimit ? VideoFrameLimit.Unlimited : limit;
    }

    private void Record()
    {
        var changes = Read();
        var limit = store.Get(KeyframeSettings.MaxVideoFrames);
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        // Ticking "No limit" isn't typing, so the number before it is kept.
        if (changes.Count > 0 && now - changes[^1].At < TypingWindow.TotalMilliseconds
            && limit != KeyframeSettings.NoVideoFrameLimit && changes[^1].Limit != KeyframeSettings.NoVideoFrameLimit)
        {
            changes.RemoveAt(changes.Count - 1);
        }

        changes.Add((now, limit));
        store.SetValue(Changes, string.Join(';', changes.TakeLast(MostChanges).Select(change => FormattableString.Invariant($"{change.At}:{change.Limit}"))));
    }

    private List<(long At, int Limit)> Read()
    {
        var changes = new List<(long At, int Limit)>();
        foreach (var pair in store.Get(Changes).Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split(':');
            if (parts.Length == 2
                && long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var at)
                && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var limit))
            {
                changes.Add((at, limit));
            }
        }

        return changes;
    }
}
