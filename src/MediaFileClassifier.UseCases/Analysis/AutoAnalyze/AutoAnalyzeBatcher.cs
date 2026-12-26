using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.UseCases.Analysis.AnalyzeItems;
using MediaFileClassifier.UseCases.Pairs;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Analysis.AutoAnalyze;

/// <summary>
/// Queues the analysis of newly imported items while "analyze automatically" is on (E06-S06-T01). Every registered
/// item lands here; the items of one burst, such as an import, are collected for <see cref="Delay"/> (or until
/// <see cref="MaxBatch"/>) and queued as one job, so an import of thousands of files doesn't create thousands of jobs.
/// </summary>
/// <remarks>
/// Items still waiting when the library closes are queued before it does, so they are analyzed when it's opened again.
/// Items still waiting when the setting is switched off are dropped. They stay Pending, so "analyze pending items" and
/// the prompt when the setting is switched on pick them up.
/// </remarks>
public sealed partial class AutoAnalyzeBatcher : IProcessingStopHandler, IDisposable
{
    /// <summary>
    /// The most items one batch holds before it is queued without waiting.
    /// </summary>
    public const int MaxBatch = 500;

    /// <summary>
    /// How long a batch collects items after its first one.
    /// </summary>
    public static readonly TimeSpan Delay = TimeSpan.FromSeconds(2);

    private readonly ISettingsStore settings;
    private readonly ISender sender;
    private readonly TimeProvider clock;
    private readonly ILogger<AutoAnalyzeBatcher> logger;
    private readonly ItemPairUpdater? pairs;
    private readonly Lock gate = new();
    private readonly HashSet<Batch> sending = [];
    private Batch? collecting;
    private ITimer? timer;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="AutoAnalyzeBatcher"/> class.
    /// </summary>
    /// <param name="settings">Tells when the setting is switched off.</param>
    /// <param name="sender">Sends <see cref="AnalyzeItemsCommand"/>.</param>
    /// <param name="clock">The clock the delay runs on.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="pairs">Pairs RAW files with their pictures before a batch is queued, so only the pictures are analyzed.</param>
    public AutoAnalyzeBatcher(ISettingsStore settings, ISender sender, TimeProvider clock, ILogger<AutoAnalyzeBatcher> logger, ItemPairUpdater? pairs = null)
    {
        this.settings = settings;
        this.sender = sender;
        this.clock = clock;
        this.logger = logger;
        this.pairs = pairs;
        settings.Changed += OnSettingChanged;
    }

    /// <summary>
    /// Gets how many items wait for the next batch.
    /// </summary>
    public int Waiting
    {
        get
        {
            lock (gate)
            {
                return collecting?.Items.Count ?? 0;
            }
        }
    }

    /// <summary>
    /// Counts the items of a library that aren't in its job queue yet: collected, or just being queued.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <returns>The number of items.</returns>
    public int CountHeld(IOpenLibrary library)
    {
        lock (gate)
        {
            return sending.Append(collecting).Sum(batch => ReferenceEquals(batch?.Scheduler.Library, library) ? batch.Items.Count : 0);
        }
    }

    /// <summary>
    /// Adds a registered item, unless automatic analysis is off in its library.
    /// </summary>
    /// <param name="scheduler">The scheduler of the item's library. That library may be closing while the next one is already the open one.</param>
    /// <param name="itemId">The item.</param>
    public void Add(IJobScheduler scheduler, Id<MediaItem> itemId)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        if (!IsOn(scheduler))
        {
            return;
        }

        Batch? other = null;
        Batch? full = null;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            if (collecting is not null && !ReferenceEquals(collecting.Scheduler, scheduler))
            {
                other = TakeLocked();
            }

            collecting ??= new Batch(scheduler);
            collecting.Items.Add(itemId);
            if (collecting.Items.Count >= MaxBatch)
            {
                full = TakeLocked();
            }
            else
            {
                timer ??= clock.CreateTimer(_ => _ = FlushAsync(), null, Delay, Timeout.InfiniteTimeSpan);
            }
        }

        _ = SendAsync(other);
        _ = SendAsync(full);
    }

    /// <summary>
    /// Queues the waiting items now.
    /// </summary>
    /// <returns>A task that completes when the batch is queued.</returns>
    public Task FlushAsync()
    {
        Batch? batch;
        lock (gate)
        {
            batch = TakeLocked();
        }

        return SendAsync(batch);
    }

    /// <inheritdoc />
    public async Task OnStoppedAsync(IJobScheduler scheduler)
    {
        Batch? waiting = null;
        Task[] underway;
        lock (gate)
        {
            // Batches whose time ended just now are still being stored.
            // The library is closing: the pairs left are made when it opens again, and the analysis itself skips hidden files.
            foreach (var batch in sending.Append(collecting).Where(batch => ReferenceEquals(batch?.Scheduler, scheduler)))
            {
                batch!.Stopping.Cancel();
            }

            underway = [.. sending.Where(batch => ReferenceEquals(batch.Scheduler, scheduler)).Select(batch => batch.Sent.Task)];
            if (ReferenceEquals(collecting?.Scheduler, scheduler))
            {
                waiting = TakeLocked();
            }
        }

        await SendAsync(waiting).ConfigureAwait(false);
        await Task.WhenAll(underway).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        settings.Changed -= OnSettingChanged;
        lock (gate)
        {
            disposed = true;
            DiscardLocked();
        }
    }

    // The library's own value: the settings store has the open library's, which may be the next one already.
    private static bool IsOn(IJobScheduler scheduler) => scheduler.Library.Library.Settings.AnalyzeAutomatically;

    // The batch counts as being sent from here on, so a library that closes now waits for it.
    private Batch? TakeLocked()
    {
        var batch = collecting;
        if (batch is not null)
        {
            sending.Add(batch);
        }

        DiscardLocked();
        return batch;
    }

    private void DiscardLocked()
    {
        collecting = null;
        timer?.Dispose();
        timer = null;
    }

    private void OnSettingChanged(object? sender, SettingChangedEventArgs e)
    {
        if (e.Setting.Key != KnownSettings.AnalyzeAutomatically.Key)
        {
            return;
        }

        lock (gate)
        {
            if (collecting is not null && !IsOn(collecting.Scheduler))
            {
                DiscardLocked();
            }
        }
    }

    private async Task SendAsync(Batch? batch)
    {
        if (batch is null)
        {
            return;
        }

        IReadOnlyCollection<Id<MediaItem>> items = batch.Items;
        try
        {
            // The setting may have changed while the batch collected.
            if (IsOn(batch.Scheduler))
            {
                items = await WithoutHiddenAsync(batch.Scheduler.Library, items, batch.Stopping.Token).ConfigureAwait(false);
                await sender.Send(new AnalyzeItemsCommand(items, Description: items.Count == 1 ? "Analyze 1 new item" : $"Analyze {items.Count} new items") { Scheduler = batch.Scheduler }).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            LogFailed(ex, items.Count);
        }
        finally
        {
            lock (gate)
            {
                sending.Remove(batch);
            }

            batch.Sent.SetResult();
        }
    }

    // The batch without the RAW files that are hidden behind their picture (E03-S08-T06), and with those that are no longer.
    private async Task<IReadOnlyCollection<Id<MediaItem>>> WithoutHiddenAsync(IOpenLibrary library, IReadOnlyCollection<Id<MediaItem>> items, CancellationToken stopping)
    {
        if (pairs is null)
        {
            return items;
        }

        var shown = new List<Id<MediaItem>>();
        try
        {
            await pairs.UpdateAsync(library, shown, stopping).ConfigureAwait(false);
            List<Id<MediaItem>> all = [.. items.Union(shown)];
            var hidden = await library.Pairs.GetMainItemsAsync(all, CancellationToken.None).ConfigureAwait(false);
            return [.. all.Where(id => !hidden.ContainsKey(id))];
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            return [.. items.Union(shown)];
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The analysis itself checks again.
            LogPairingFailed(exception);
            return [.. items.Union(shown)];
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't pair the new RAW files before their analysis")]
    private partial void LogPairingFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't queue the automatic analysis of {Count} new items")]
    private partial void LogFailed(Exception exception, int count);

    private sealed class Batch(IJobScheduler scheduler)
    {
        public IJobScheduler Scheduler { get; } = scheduler;

        public List<Id<MediaItem>> Items { get; } = [];

        // Never disposed: it has no timer and no wait handle.
        public CancellationTokenSource Stopping { get; } = new();

        public TaskCompletionSource Sent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
