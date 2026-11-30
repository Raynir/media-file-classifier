using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Domain.Tests.Duplicates;

/// <summary>
/// Tests for <see cref="DuplicateResolutionPlan"/>: the safety rules of duplicate resolution (E12-S04-T07).
/// </summary>
public sealed class DuplicateResolutionPlanTests
{
    private readonly Id<MediaItem> keeper = Id<MediaItem>.New();
    private readonly Id<MediaItem> first = Id<MediaItem>.New();
    private readonly Id<MediaItem> second = Id<MediaItem>.New();

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Create_WhateverTheOptions_NeverRemovesOrTrashesTheKeeper(bool remove, bool trash)
    {
        var plan = DuplicateResolutionPlan.Create([first, keeper, second], keeper, new DuplicateResolutionOptions(true, remove, trash));

        Assert.DoesNotContain(keeper, plan.ToRemove);
        Assert.DoesNotContain(keeper, plan.ToTrash);
        Assert.DoesNotContain(keeper, plan.Others);
        Assert.Equal(DuplicateMemberAction.Kept, plan.PlannedAction(keeper));
    }

    [Fact]
    public void Create_WithoutRemoval_RemovesAndTrashesNothing()
    {
        var plan = DuplicateResolutionPlan.Create([keeper, first, second], keeper, new DuplicateResolutionOptions(true, false, false));

        Assert.Empty(plan.ToRemove);
        Assert.Empty(plan.ToTrash);
        Assert.Equal(DuplicateMemberAction.Retained, plan.PlannedAction(first));
    }

    [Fact]
    public void Create_RemovalWithoutTrash_NeverTrashes()
    {
        var plan = DuplicateResolutionPlan.Create([keeper, first, second], keeper, new DuplicateResolutionOptions(true, true, false));

        Assert.Equal([first, second], plan.ToRemove);
        Assert.Empty(plan.ToTrash);
        Assert.Equal(DuplicateMemberAction.Removed, plan.PlannedAction(second));
    }

    [Fact]
    public void Create_Trash_TrashesEveryOtherMemberOnly()
    {
        var plan = DuplicateResolutionPlan.Create([keeper, first, second], keeper, new DuplicateResolutionOptions(true, true, true));

        Assert.Equal([first, second], plan.ToTrash);
        Assert.Equal(DuplicateMemberAction.TrashRequested, plan.PlannedAction(first));
    }

    [Fact]
    public void Create_ListedTwice_CountsAMemberOnce()
    {
        var plan = DuplicateResolutionPlan.Create([keeper, first, first], keeper, new DuplicateResolutionOptions(true, true, true));

        Assert.Equal([first], plan.ToTrash);
    }

    [Fact]
    public void Create_TrashWithoutRemoval_Throws() =>
        Assert.Throws<ArgumentException>(() => DuplicateResolutionPlan.Create([keeper, first], keeper, new DuplicateResolutionOptions(true, false, true)));

    [Fact]
    public void Create_KeeperNotAMember_Throws() =>
        Assert.Throws<ArgumentException>(() => DuplicateResolutionPlan.Create([first, second], keeper, new DuplicateResolutionOptions(true, true, true)));

    [Fact]
    public void Create_FewerThanTwoMembers_Throws()
    {
        Assert.Throws<ArgumentException>(() => DuplicateResolutionPlan.Create([keeper], keeper, new DuplicateResolutionOptions(true, true, true)));
        Assert.Throws<ArgumentException>(() => DuplicateResolutionPlan.Create([keeper, keeper], keeper, new DuplicateResolutionOptions(true, true, true)));
    }
}
