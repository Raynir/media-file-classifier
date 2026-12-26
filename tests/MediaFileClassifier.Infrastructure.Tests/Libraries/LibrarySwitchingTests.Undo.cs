using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Jobs;
using MediaFileClassifier.Testing.Libraries;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Activity.RecordActivity;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Metadata.UndoBulkEdit;
using MediaFileClassifier.UseCases.Review.UndoReviewAction;
using MediatR;

namespace MediaFileClassifier.Infrastructure.Tests.Libraries;

public sealed partial class LibrarySwitchingTests
{
    // More than one batch of the repository, so an undo can be held between two of them.
    private const int UndoItems = 200;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Switch_DuringAnUndo_WaitsForItToFinish(bool review)
    {
        Start();
        using var gate = new ManualResetEventSlim();
        var armed = false;
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await PumpAsync(switcher.SwitchAsync(Family, async token => HeldLibrary.Wrap(await family.Store.OpenAsync(Family, token), reached, gate, () => armed), Token));
        var library = session.Current!;
        var items = Enumerable.Range(0, UndoItems).Select(family.NewItem).ToList();
        await library.Items.AddRangeAsync(items, Token);
        var ids = items.Select(item => item.Id).ToList();
        var publisher = new NullPublisher();
        var sender = new ActivitySender(() => session.Current);

        Func<Task> undo;
        if (review)
        {
            var stack = new ReviewUndoStack(session);
            stack.Push(new ReviewUndoEntry(ReviewUndoAction.Accept, ids)
            {
                Snapshots = ids.ToDictionary(id => id, id => new ReviewItemSnapshot(new ItemMetadata(id).CaptureReviewLayer(), new ReviewState(ReviewStatus.Unreviewed, null, null))),
            });
            var handler = new UndoReviewActionCommandHandler(session, stack, publisher, sender: sender, work: work);
            undo = () => handler.Handle(new UndoReviewActionCommand(), Token);
        }
        else
        {
            var store = new BulkUndoStore(session);
            store.Set(ids.ToDictionary(id => id, id => new ItemMetadata(id).CaptureUserLayer()));
            var handler = new UndoBulkEditCommandHandler(session, store, publisher, sender, work);
            undo = () => handler.Handle(new UndoBulkEditCommand(), Token);
        }

        armed = true;
        var undoing = Task.Run(undo, Token);
        await reached.Task.WaitAsync(TestWait.DefaultTimeout, Token);
        // Nothing to ask about: the switch only waits.
        Assert.Empty(work.GetRunning(library));
        var switching = SwitchAsync(Archive);
        // Refused work means the switch is closing the library; only the time after that counts.
        await TestWait.UntilAsync(
            () =>
            {
                using var probe = work.Begin(library, LibraryWorkKind.Undo, Token);
                return probe.Token.IsCancellationRequested;
            },
            () => "the switch didn't get to closing the library");
        var closing = clock.GetUtcNow();
        await TestWait.UntilAsync(() => clock.GetUtcNow() > closing + (2 * JobScheduler.StopGracePeriod), () => "the grace period didn't pass");
        Assert.False(switching.IsCompleted);
        Assert.Same(library, session.Current);

        gate.Set();
        await undoing.WaitAsync(TestWait.DefaultTimeout, Token);
        await switching;

        Assert.Equal(UndoItems, publisher.Written);
        Assert.Equal(Archive, session.Current!.Layout.RootDirectory);

        // Its activity entry was written for the library it belongs to, while that one was still open.
        var (entry, open) = Assert.Single(sender.Entries);
        Assert.Same(library, entry.Library);
        Assert.Same(library, open);
    }

    private sealed class ActivitySender(Func<IOpenLibrary?> current) : ISender
    {
        public List<(RecordActivityCommand Entry, IOpenLibrary? Open)> Entries { get; } = [];

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default)
            where TRequest : IRequest
        {
            if (request is RecordActivityCommand entry)
            {
                Entries.Add((entry, current()));
            }

            return Task.CompletedTask;
        }

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is RecordActivityCommand entry)
            {
                Entries.Add((entry, current()));
            }

            return Task.FromResult<TResponse>(default!);
        }

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class NullPublisher : IPublisher
    {
        public int Written { get; private set; }

        public Task Publish(object notification, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
            where TNotification : INotification
        {
            if (notification is UseCases.Metadata.ItemsMetadataChanged changed)
            {
                Written = changed.ItemIds.Count;
            }

            return Task.CompletedTask;
        }
    }
}
