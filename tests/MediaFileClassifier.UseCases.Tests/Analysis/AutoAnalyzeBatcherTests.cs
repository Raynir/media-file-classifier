#pragma warning disable RS0030 // wall-clock reads in test data or the real clock for the code under test, MFC-1137
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Libraries;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.UseCases.Analysis.AnalyzeItems;
using MediaFileClassifier.UseCases.Analysis.AutoAnalyze;
using MediaFileClassifier.UseCases.Import;
using MediaFileClassifier.UseCases.Pairs;
using MediaFileClassifier.UseCases.Tests.Libraries;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.UseCases.Tests.Analysis;

/// <summary>
/// Tests for <see cref="AutoAnalyzeBatcher"/> and <see cref="AutoAnalyzeHandler"/>: automatic analysis of imported items
/// (E06-S06-T01).
/// </summary>
public sealed class AutoAnalyzeBatcherTests : IDisposable
{
    private readonly InMemorySettingsStore settings = new() { IsLibraryOpen = true };
    private readonly RecordingScheduler scheduler = new() { OpenLibrary = NewLibrary() };
    private readonly RecordingSender sender = new();
    private readonly AutoAnalyzeBatcher batcher;

    public AutoAnalyzeBatcherTests()
    {
        // The clock never moves, so a batch goes out only when a test flushes or fills it, not after its 2 s delay.
        batcher = new AutoAnalyzeBatcher(settings, sender, new ManualClock(), NullLogger<AutoAnalyzeBatcher>.Instance);
    }

    public void Dispose() => batcher.Dispose();

    [Fact]
    public async Task Flush_QueuesTheCollectedItemsAsOneJob()
    {
        var items = Enumerable.Range(0, 3).Select(_ => Id<MediaItem>.New()).ToList();

        foreach (var item in items)
        {
            batcher.Add(scheduler, item);
        }

        await batcher.FlushAsync();

        var command = Assert.Single(sender.Commands);
        Assert.Equal(items, command.ItemIds);
        Assert.Null(command.Analyzers);
        Assert.Equal(0, batcher.Waiting);
    }

    [Fact]
    public async Task Handler_PassesTheRegisteredItemOn()
    {
        var item = Id<MediaItem>.New();

        await new AutoAnalyzeHandler(batcher).Handle(new MediaItemRegistered(item, Id<IndexedFolder>.New(), scheduler), CancellationToken.None);
        await batcher.FlushAsync();

        Assert.Equal([item], Assert.Single(sender.Commands).ItemIds);
    }

    [Fact]
    public async Task Add_QueuesAtOnce_WhenTheBatchIsFull()
    {
        for (var count = 0; count < AutoAnalyzeBatcher.MaxBatch; count++)
        {
            batcher.Add(scheduler, Id<MediaItem>.New());
        }

        await sender.Queued.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(AutoAnalyzeBatcher.MaxBatch, Assert.Single(sender.Commands).ItemIds.Count);
        Assert.Equal(0, batcher.Waiting);
    }

    [Fact]
    public async Task Add_QueuesNothing_WhenAutoAnalyzeIsOff()
    {
        SwitchOff();

        batcher.Add(scheduler, Id<MediaItem>.New());
        await batcher.FlushAsync();

        Assert.Empty(sender.Commands);
        Assert.Equal(0, batcher.Waiting);
    }

    [Fact]
    public async Task Flush_QueuesNothing_WhenTheSettingWasSwitchedOffWhileCollecting()
    {
        batcher.Add(scheduler, Id<MediaItem>.New());

        SwitchOff();
        await batcher.FlushAsync();

        Assert.Empty(sender.Commands);
    }

    [Fact]
    public async Task Stopped_QueuesTheWaitingItemsInTheirOwnScheduler()
    {
        var item = Id<MediaItem>.New();
        batcher.Add(scheduler, item);

        await batcher.OnStoppedAsync(new RecordingScheduler { OpenLibrary = NewLibrary() });
        Assert.Equal(1, batcher.Waiting);

        await batcher.OnStoppedAsync(scheduler);
        var command = Assert.Single(sender.Commands);
        Assert.Equal([item], command.ItemIds);
        Assert.Same(scheduler, command.Scheduler);
        Assert.Equal(0, batcher.Waiting);
    }

    [Fact]
    public async Task Stopped_WaitsForABatchThatIsBeingQueued()
    {
        var stored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sender.Storing = stored.Task;
        batcher.Add(scheduler, Id<MediaItem>.New());
        var flush = batcher.FlushAsync();

        var stopped = batcher.OnStoppedAsync(scheduler);
        Assert.False(stopped.IsCompleted);

        stored.SetResult();
        await stopped.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await flush;
        Assert.Single(sender.Commands);
    }

    [Fact]
    public async Task Stopped_WhilePairsAreMade_DoesNotWaitForThem_AndQueuesTheBatch()
    {
        // The pairs of a big library can take a while, and closing it must not wait for them.
        var library = NewLibrary();
        ((InMemoryItemPairRepository)library.Pairs).Reading = new TaskCompletionSource().Task;
        var closing = new RecordingScheduler { OpenLibrary = library };
        using var pairs = new ItemPairUpdater(new FakePublisher(), TimeProvider.System);
        using var pairing = new AutoAnalyzeBatcher(settings, sender, new ManualClock(), NullLogger<AutoAnalyzeBatcher>.Instance, pairs);
        var item = Id<MediaItem>.New();
        pairing.Add(closing, item);
        var flush = pairing.FlushAsync();
        Assert.False(flush.IsCompleted);

        await pairing.OnStoppedAsync(closing).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        await flush;
        Assert.Equal([item], Assert.Single(sender.Commands).ItemIds);
    }

    [Fact]
    public async Task Add_KeepsTheItemsOfTwoLibrariesApart()
    {
        var other = new RecordingScheduler { OpenLibrary = NewLibrary() };
        var (first, second) = (Id<MediaItem>.New(), Id<MediaItem>.New());

        batcher.Add(scheduler, first);
        batcher.Add(other, second);
        await batcher.FlushAsync();

        Assert.Equal([(scheduler, first), (other, second)], sender.Commands.Select(command => ((RecordingScheduler)command.Scheduler!, command.ItemIds.Single())));
    }

    [Fact]
    public async Task Flush_KeepsWorking_WhenQueueingFails()
    {
        sender.Failure = new InvalidOperationException("no scheduler");
        batcher.Add(scheduler, Id<MediaItem>.New());

        await batcher.FlushAsync();

        sender.Failure = null;
        batcher.Add(scheduler, Id<MediaItem>.New());
        await batcher.FlushAsync();
        Assert.Single(sender.Commands);
    }

    private static FakeOpenLibrary NewLibrary() => new(LibraryLayout.For(Path.GetTempPath(), "auto"), "auto");

    private void SwitchOff()
    {
        var library = scheduler.Library.Library;
        library.ChangeSettings(library.Settings with { AnalyzeAutomatically = false }, DateTimeOffset.UnixEpoch);
        settings.SetValue(KnownSettings.AnalyzeAutomatically, false);
    }

    private sealed class RecordingSender : FakeSender
    {
        public List<AnalyzeItemsCommand> Commands { get; } = [];

        public TaskCompletionSource Queued { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Exception? Failure { get; set; }

        public Task Storing { get; set; } = Task.CompletedTask;

        public override async Task<TResponse> Send<TResponse>(MediatR.IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            await Storing;
            return await base.Send(request, cancellationToken);
        }

        protected override object? Handle(object request)
        {
            if (Failure is { } failure)
            {
                throw failure;
            }

            Commands.Add((AnalyzeItemsCommand)request);
            Queued.TrySetResult();
            return null;
        }
    }
}
