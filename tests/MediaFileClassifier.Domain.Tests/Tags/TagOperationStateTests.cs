using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;

namespace MediaFileClassifier.Domain.Tests.Tags;

/// <summary>
/// Tests for the states of a tag operation and the rules it adds and takes back (D1181).
/// </summary>
public sealed class TagOperationStateTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    private static readonly TagName Puppy = TagName.From("puppy");
    private static readonly TagName Dog = TagName.From("dog");

    [Theory]
    [InlineData(TagOperationState.New, false, false)]
    [InlineData(TagOperationState.Running, false, false)]
    [InlineData(TagOperationState.Stopped, true, true)]
    [InlineData(TagOperationState.Failed, true, true)]
    [InlineData(TagOperationState.Completed, false, true)]
    [InlineData(TagOperationState.Undoing, false, false)]
    [InlineData(TagOperationState.UndoStopped, false, true)]
    [InlineData(TagOperationState.Undone, false, false)]
    public void Ask_OnlyOffersWhatTheStateAllows(TagOperationState state, bool canContinue, bool canUndo)
    {
        var operation = Merge() with { State = state, Waiting = null };

        Assert.Equal((canContinue, canUndo), (operation.Ask(TagOperationAction.Run, Now) is not null, operation.Ask(TagOperationAction.Undo, Now) is not null));
        Assert.Null((operation with { Waiting = TagOperationAction.Undo }).Ask(TagOperationAction.Undo, Now));
    }

    [Theory]
    [InlineData(true, false, TagOperationState.Completed, true)]
    [InlineData(false, false, TagOperationState.Stopped, false)]
    [InlineData(false, true, TagOperationState.Failed, false)]
    public void End_KeepsTheRulesOnlyWhenComplete(bool isComplete, bool hasFailed, TagOperationState state, bool keepsRules)
    {
        var (running, rules) = Begin(Merge(), TagRuleSet.Empty);
        Assert.Equal((TagOperationState.Running, "dog"), (running.State, rules.Find(Puppy)?.Target?.Value));

        var (ended, after) = running.End(rules, isComplete, hasFailed, Now)!.Value;

        Assert.Equal((state, keepsRules), (ended.State, after.Find(Puppy) is not null));
        Assert.Null(ended.End(after, isComplete: true, hasFailed: false, Now));
    }

    [Fact]
    public void Stop_PutsBackTheRuleTheOperationReplaced_ButNotOneChangedSince()
    {
        var before = TagRuleSet.Empty.Merge([Puppy], TagName.From("pup"), null, Now);
        var (running, rules) = Begin(Merge(), before);

        Assert.Equal("pup", running.End(rules, isComplete: false, hasFailed: false, Now)!.Value.Rules.Find(Puppy)!.Target!.Value);

        var changed = rules.Block([Puppy], Now.AddMinutes(1));
        var kept = running.End(changed, isComplete: false, hasFailed: false, Now)!.Value.Rules.Find(Puppy);
        Assert.NotNull(kept);
        Assert.Null(kept.Target);
    }

    [Fact]
    public void Undo_DropsTheRulesWhenItBegins()
    {
        var (running, rules) = Begin(Merge(), TagRuleSet.Empty);
        var (completed, _) = running.End(rules, isComplete: true, hasFailed: false, Now)!.Value;

        var (undoing, after) = Begin(completed.Ask(TagOperationAction.Undo, Now)!, rules);

        Assert.Equal(TagOperationState.Undoing, undoing.State);
        Assert.Empty(after.Rules);
        Assert.Equal(TagOperationState.Undone, undoing.End(after, isComplete: true, hasFailed: false, Now)!.Value.Operation.State);
        Assert.Equal(TagOperationState.UndoStopped, undoing.End(after, isComplete: false, hasFailed: true, Now)!.Value.Operation.State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Delete_AddsABlockOnlyIfAsked(bool blocks)
    {
        var delete = new TagOperation { Kind = MetadataOperationKind.TagDelete, Sources = [Puppy], Blocks = blocks, Waiting = TagOperationAction.Run };

        Assert.Equal(blocks ? 1 : 0, Begin(delete, TagRuleSet.Empty).Rules.Rules.Count);
    }

    private static TagOperation Merge() =>
        new() { Kind = MetadataOperationKind.TagMerge, Sources = [Puppy], Target = Dog, Waiting = TagOperationAction.Run };

    private static (TagOperation Operation, TagRuleSet Rules) Begin(TagOperation operation, TagRuleSet rules) =>
        operation.Begin(rules, Id<ProcessingJob>.New(), null, Now)!.Value;
}
