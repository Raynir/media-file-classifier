using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;
using MediaFileClassifier.Infrastructure.Jobs;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.Jobs;
using MediaFileClassifier.Infrastructure.Tests.Media;
using MediaFileClassifier.Infrastructure.Tests.Search;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediaFileClassifier.UseCases.Metadata;
using MediaFileClassifier.UseCases.Tags.Operations;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Tags;

/// <summary>
/// A real library with the tag commands, their job and a scheduler that runs it (E07-S05).
/// </summary>
internal sealed class TagOperationBed : IAsyncDisposable
{
    private readonly List<ItemsMetadataChanged> published = [];
    private ServiceProvider services = null!;
    private TaskCompletionSource workCancelled = null!;
    private int added;

    private TagOperationBed(LibraryTestBed library) => Library = library;

    public LibraryTestBed Library { get; }

    public IOpenLibrary Open => Library.Library;

    public JobScheduler Scheduler { get; private set; } = null!;

    public ISender Sender => services.GetRequiredService<ISender>();

    public TagOperationQueue Queue => services.GetRequiredService<TagOperationQueue>();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static async Task<TagOperationBed> CreateAsync()
    {
        var bed = new TagOperationBed(await LibraryTestBed.CreateAsync());
        bed.Start();
        return bed;
    }

    public async Task RestartAsync()
    {
        await StopAsync();
        await Library.ReopenAsync();
        Start();
    }

    public async Task<MediaItem> AddAsync(params string[] tags)
    {
        var item = Library.NewItem(++added);
        await Open.Items.AddAsync(item, Token);
        if (tags.Length > 0)
        {
            await AnalyzeAsync(item, tags);
        }

        return item;
    }

    public async Task AnalyzeAsync(MediaItem item, params string[] tags)
    {
        var run = AnalysisRun.Start(item.Id, AnalyzerKeys.Describer, Library.Model, "p1", Library.Clock.Tick());
        run.Complete(Library.Clock.Tick());
        var now = Library.Clock.GetUtcNow();
        await Open.AnalyzerStates.ApplyRunAsync(
            run, [], [.. tags.Select(tag => TagAssignment.Ai(run, TagName.From(tag), 0.5, now))], 1, AnalyzerState.Done(item.Id, AnalyzerKeys.Describer, run.Id, now), Token);
    }

    public Task ChangeAsync(MediaItem item, Action<ItemMetadata> change) => Open.Metadata.UpdateAsync(item.Id, change, Token);

    /// <summary>
    /// Gets the tags an item shows.
    /// </summary>
    /// <returns>The tags in alphabetical order, joined by spaces.</returns>
    public async Task<string> TagsAsync(MediaItem item) =>
        string.Join(' ', (await Open.Metadata.GetAsync(item.Id, Token)).GetEffectiveTags().Select(tag => tag.Tag.Value).Order(StringComparer.Ordinal));

    public async Task<TagOperation> UntilAsync(TagOperationResult asked, TagOperationState state)
    {
        Assert.Equal(TagOperationOutcome.Queued, asked.Outcome);
        return (await TestWait.UntilAsync(
            token => Open.TagOperations.FindAsync(asked.OperationId!.Value, token),
            operation => operation is { IsActive: false } && operation.State == state,
            operation => $"the operation to be {state}; it's {operation?.State.ToString() ?? "missing"}, waiting: {operation?.Waiting}"))!;
    }

    /// <summary>
    /// Waits until an operation's job has ended. The changed items are announced and the activity is recorded after the
    /// operation's last state, so a test that reads either waits for the job and not only for the state.
    /// </summary>
    /// <param name="operation">The operation, as last read.</param>
    /// <param name="state">The state the job ends in.</param>
    /// <returns>A task that completes when the job is in that state.</returns>
    public async Task UntilJobEndsAsync(TagOperation operation, ProcessingJobState state) =>
        await TestWait.UntilAsync(token => Open.Jobs.GetJobAsync(operation.JobId!.Value, token), job => job?.State == state, job => $"the job to be {state}; it's {job?.State}");

    /// <summary>
    /// Pauses a running operation's job and lets its grace period pass, until its work is told to stop, and so is
    /// everything the work made from its token.
    /// </summary>
    /// <param name="operationId">The operation.</param>
    /// <returns>A task that completes when the work's token is cancelled.</returns>
    public async Task InterruptAsync(Id<MetadataOperation> operationId)
    {
        var running = await Open.TagOperations.FindAsync(operationId, Token);
        await Scheduler.PauseJobAsync(running!.JobId!.Value, Token);
        Library.Clock.Advance(JobScheduler.StopGracePeriod);
        await workCancelled.Task.WaitAsync(TestWait.Scale(TestWait.DefaultTimeout), Token);
    }

    /// <summary>
    /// Runs an action once, when the first items of an operation are written. The operation waits for it.
    /// </summary>
    /// <param name="action">The action.</param>
    public void OnceWritten(Func<TagOperationProgress, Task> action)
    {
        var ran = 0;
        Queue.Changed += (_, _) =>
        {
            if (Queue.Progress is { Done: > 0 } progress && Interlocked.Exchange(ref ran, 1) == 0)
            {
                // Outside the write that reports: what the action writes isn't part of it.
                using (ExecutionContext.SuppressFlow())
                {
                    Task.Run(() => action(progress), CancellationToken.None).Wait(TestWait.Scale(TestWait.DefaultTimeout), CancellationToken.None);
                }
            }
        };
    }

    public Task<IReadOnlyList<ActivityEvent>> ActivityAsync() =>
        Open.Activity.GetPageAsync(new ActivityFilter([ActivityEventType.TagChange]), 0, 100, Token);

    public async Task<int> FindAsync(string tag) => (await Open.Tags.CountItemsAsync([TagName.From(tag)], Token)).Items;

    public int PublishedItems()
    {
        lock (published)
        {
            return published.SelectMany(change => change.ItemIds).Distinct().Count();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        await Library.DisposeAsync();
    }

    private async Task StopAsync()
    {
        await Scheduler.DisposeAsync();
        await services.DisposeAsync();
    }

    private void Start()
    {
        var tracker = new JobProgressTracker(Library.Clock);
        services = new ServiceCollection()
            .AddSingleton<ILibrarySession>(new TestSession(Open))
            .AddSingleton<TimeProvider>(Library.Clock)
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .AddSingleton<IJobProgress>(tracker)
            .AddSingleton<IJobSystem>(new CurrentJobs(() => Scheduler))
            .AddSingleton(FormatTestSupport.CreateRegistry())
            .AddSingleton<IFilterDefinition, TagsFilter>()
            .AddUseCases()
            .AddSingleton<INotificationHandler<ItemsMetadataChanged>>(new Recorder(published))
            .BuildServiceProvider();
        var limits = new Dictionary<ResourcePool, int> { [ResourcePool.Io] = 2, [ResourcePool.Cpu] = 1, [ResourcePool.Ai] = 1 };
        Scheduler = new JobScheduler(
            Open,
            [new WatchedStage(this, ActivatorUtilities.CreateInstance<TagOperationStage>(services)), new TestStageHandler(PackageImportJobs.Stage, ResourcePool.Io)],
            limits,
            tracker,
            Library.Clock,
            NullLogger.Instance);
        Scheduler.Start(startPaused: false);
    }

    private sealed class WatchedStage(TagOperationBed bed, TagOperationStage inner) : IStageHandler
    {
        public string Stage => inner.Stage;

        public ResourcePool Pool => inner.Pool;

        public Task HandleAsync(WorkItemContext context, CancellationToken cancellationToken)
        {
            // Not the token's IsCancellationRequested: that is true before the tokens linked to it are cancelled, so the
            // work could still write its next items (MFC-1234). Callbacks run last registered first, so this one, made
            // before the stage makes its own, runs after them.
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            cancellationToken.Register(() => cancelled.TrySetResult());
            bed.workCancelled = cancelled;
            return inner.HandleAsync(context, cancellationToken);
        }
    }

    private sealed class CurrentJobs(Func<IJobScheduler> current) : IJobSystem
    {
        public IJobScheduler? Current => current();

        public Task<IJobScheduler> StartAsync(IOpenLibrary library, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task StopAsync() => throw new NotSupportedException();

        public Task<int> CountPendingAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class Recorder(List<ItemsMetadataChanged> published) : INotificationHandler<ItemsMetadataChanged>
    {
        public Task Handle(ItemsMetadataChanged notification, CancellationToken cancellationToken)
        {
            lock (published)
            {
                published.Add(notification);
            }

            return Task.CompletedTask;
        }
    }
}
