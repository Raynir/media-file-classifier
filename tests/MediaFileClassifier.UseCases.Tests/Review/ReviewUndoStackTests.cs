using MediaFileClassifier.Domain.Identity;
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

    private static ReviewUndoEntry Entry(ReviewUndoAction action) => new(action, [Id<MediaItem>.New()]);
}
