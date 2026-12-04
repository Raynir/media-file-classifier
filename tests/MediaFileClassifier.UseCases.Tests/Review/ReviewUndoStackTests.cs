using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Tests.Analysis;
using MediatR;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.UseCases.Review.UndoReviewAction;
using MediaFileClassifier.UseCases.Tests.Libraries;

namespace MediaFileClassifier.UseCases.Tests.Review;

/// <summary>
/// Tests for <see cref="ReviewUndoStack"/> (E08-S03-T04, D630): the last 50 review actions, newest first, kept until
/// another library is opened.
/// </summary>
public sealed class ReviewUndoStackTests
{
    [Fact]
    public void Pop_TakesTheNewestFirst_AndNothingWhenEmpty()
    {
        using var stack = new ReviewUndoStack();
        stack.Push(Entry(ReviewUndoAction.Accept));
        stack.Push(Entry(ReviewUndoAction.Reject));

        Assert.Equal(ReviewUndoAction.Reject, stack.Last?.Action);
        Assert.Equal(ReviewUndoAction.Reject, stack.Pop()?.Action);
        Assert.Equal(ReviewUndoAction.Accept, stack.Pop()?.Action);
        Assert.Null(stack.Pop());
        Assert.Null(stack.Last);
    }

    [Fact]
    public void Push_BeyondTheCapacity_DropsTheOldest()
    {
        using var stack = new ReviewUndoStack();
        var first = Entry(ReviewUndoAction.Skip);
        stack.Push(first);
        for (var i = 0; i < ReviewUndoStack.Capacity; i++)
        {
            stack.Push(Entry(ReviewUndoAction.Accept));
        }

        Assert.Equal(ReviewUndoStack.Capacity, stack.Count);
        var popped = new List<ReviewUndoEntry>();
        while (stack.Pop() is { } entry)
        {
            popped.Add(entry);
        }

        Assert.DoesNotContain(first, popped);
    }

    [Fact]
    public void Push_BeyondTheItemCapacity_DropsTheOldestActions_ButKeepsTheNewest()
    {
        using var stack = new ReviewUndoStack();
        stack.Push(Bulk(ReviewUndoAction.Accept, ReviewUndoStack.ItemCapacity / 2));
        stack.Push(Bulk(ReviewUndoAction.Reject, ReviewUndoStack.ItemCapacity / 2));
        stack.Push(Bulk(ReviewUndoAction.Edit, 3));

        Assert.Equal(2, stack.Count);
        Assert.Equal(ReviewUndoAction.Edit, stack.Pop()?.Action);
        Assert.Equal(ReviewUndoAction.Reject, stack.Pop()?.Action);

        // One action over the cap on its own is still kept: it is the newest.
        stack.Push(Bulk(ReviewUndoAction.Accept, ReviewUndoStack.ItemCapacity + 1));
        Assert.Equal(1, stack.Count);
    }

    [Fact]
    public async Task UndoingAReanalyze_PutsTheEntryBack_WhenCancellingItsJobFails()
    {
        var session = new FakeLibrarySession();
        await session.SetCurrentAsync(new FakeOpenLibrary(LibraryLayout.For(Path.GetTempPath(), "x"), "x"));
        using var stack = new ReviewUndoStack(session);
        var entry = new ReviewUndoEntry(ReviewUndoAction.Reanalyze, [Id<MediaItem>.New()]) { JobId = Id<ProcessingJob>.New() };
        stack.Push(entry);
        var handler = new UndoReviewActionCommandHandler(session, stack, new NoPublisher(), new FakeJobSystem(new RecordingScheduler()));

        await Assert.ThrowsAsync<NotSupportedException>(() => handler.Handle(new UndoReviewActionCommand(), CancellationToken.None));

        Assert.Same(entry, stack.Last);
    }

    [Fact]
    public async Task UndoingAReanalyze_CancelsItsJob_AndTakesTheEntryOffTheStack()
    {
        var session = new FakeLibrarySession();
        await session.SetCurrentAsync(new FakeOpenLibrary(LibraryLayout.For(Path.GetTempPath(), "x"), "x"));
        using var stack = new ReviewUndoStack(session);
        var scheduler = new RecordingScheduler { CancelWorks = true };
        var items = new[] { Id<MediaItem>.New(), Id<MediaItem>.New() };
        var jobId = Id<ProcessingJob>.New();
        stack.Push(new ReviewUndoEntry(ReviewUndoAction.Reanalyze, items) { JobId = jobId });
        var handler = new UndoReviewActionCommandHandler(session, stack, new NoPublisher(), new FakeJobSystem(scheduler));

        var result = await handler.Handle(new UndoReviewActionCommand(), CancellationToken.None);

        Assert.Equal(ReviewUndoAction.Reanalyze, result.Action);
        Assert.Equal(items, result.ItemIds);
        Assert.Equal([jobId], scheduler.Cancelled);
        Assert.Equal(0, stack.Count);
    }

    [Fact]
    public async Task OpeningAnotherLibrary_EmptiesTheStack_AndRaisesChanged()
    {
        var session = new FakeLibrarySession();
        using var stack = new ReviewUndoStack(session);
        stack.Push(Entry(ReviewUndoAction.Accept));
        var changes = 0;
        stack.Changed += (_, _) => changes++;

        await session.SetCurrentAsync(null);

        Assert.Equal((0, 1), (stack.Count, changes));
    }

    private static ReviewUndoEntry Bulk(ReviewUndoAction action, int count) =>
        new(action, [.. Enumerable.Range(0, count).Select(_ => Id<MediaItem>.New())]);

    private sealed class NoPublisher : IPublisher
    {
        public Task Publish(object notification, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
            where TNotification : INotification => Task.CompletedTask;
    }

    private static ReviewUndoEntry Entry(ReviewUndoAction action) => new(action, [Id<MediaItem>.New()]);
}
