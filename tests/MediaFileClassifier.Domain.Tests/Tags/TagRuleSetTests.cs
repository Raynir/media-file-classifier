using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Tags;

namespace MediaFileClassifier.Domain.Tests.Tags;

/// <summary>
/// Tests for a library's tag rules (E07-S05-T03, D1177, D1178, D1182).
/// </summary>
public sealed class TagRuleSetTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Merge_ThenMergingTheTarget_LeadsToTheLastName()
    {
        var rules = Merge(Merge(TagRuleSet.Empty, "dog", "puppy"), "animal", "dog");

        Assert.Equal("animal", Apply(rules, "puppy"));
        Assert.Equal("animal", Apply(rules, "DOG"));
        Assert.Equal("animal", rules.Find(TagName.From("puppy"))!.Target!.Value);
        Assert.Equal("cat", Apply(rules, "cat"));
    }

    [Fact]
    public void Apply_FollowsAChainThatTakingARuleBackLeft_AndEndsInACircle()
    {
        var chain = new TagRuleSet([Rule("puppy", "dog"), Rule("dog", "beast")]);
        var circle = new TagRuleSet([Rule("puppy", "dog"), Rule("dog", "puppy")]);

        Assert.Equal("beast", Apply(chain, "puppy"));
        Assert.NotNull(Apply(circle, "puppy"));

        static TagRule Rule(string source, string target) => new(TagName.From(source), TagName.From(target), Now);
    }

    [Fact]
    public void RenamingBack_RemovesTheFirstRule()
    {
        var rules = Merge(Merge(TagRuleSet.Empty, "dog", "puppy"), "puppy", "dog");

        Assert.Null(rules.Find(TagName.From("puppy")));
        Assert.Equal("puppy", Apply(rules, "puppy"));
        Assert.Equal("puppy", Apply(rules, "dog"));
    }

    [Fact]
    public void Block_StopsTheNameAndWhatLeadsToIt_UntilItIsRemoved()
    {
        var merged = Merge(TagRuleSet.Empty, "dog", "puppy");
        var blocked = merged.Block(Names("Dog"), Now);

        Assert.Null(Apply(blocked, "dog"));
        Assert.Null(Apply(blocked, "puppy"));
        Assert.Equal("dog", Apply(blocked.Remove(Names("dog")), "puppy"));
    }

    [Fact]
    public void Merge_ReplacesTheBlockOfASource_AndKeepsTheBlockOfTheTarget()
    {
        var rules = Merge(TagRuleSet.Empty.Block(Names("blurry", "bad"), Now), "blur", "blurry");
        Assert.Equal("blur", Apply(rules, "blurry"));

        rules = Merge(rules, "bad", "poor");
        Assert.Null(Apply(rules, "poor"));
        Assert.Null(Apply(rules, "bad"));
    }

    [Fact]
    public void Merge_OfTheTargetItself_OnlyChangesTheSpelling()
    {
        var rules = Merge(TagRuleSet.Empty, "Dog", "dog");
        Assert.Equal("Dog", Apply(rules, "DOG"));
        Assert.Equal("пёс", rules.Apply(TagName.From("dog"), "пёс")!.Value.OtherForm);

        Assert.Empty(Merge(TagRuleSet.Empty, "dog", "dog").Rules);
    }

    [Fact]
    public void Apply_GivesTheTargetsForm_NotTheSources()
    {
        var rules = TagRuleSet.Empty.Merge(Names("puppy"), TagName.From("dog"), "пёс", Now);

        Assert.Equal("пёс", rules.Apply(TagName.From("puppy"), "щенок")!.Value.OtherForm);
        Assert.Null(Merge(TagRuleSet.Empty, "dog", "puppy").Apply(TagName.From("puppy"), "щенок")!.Value.OtherForm);
    }

    [Fact]
    public void Revert_PutsBackWhatTheChangeReplaced_ButKeepsLaterChanges()
    {
        var first = Merge(TagRuleSet.Empty, "dog", "puppy", "doggy");
        var second = Merge(first, "animal", "dog");
        var changes = first.ChangesTo(second);
        Assert.Equal(3, changes.Count);

        Assert.Empty(first.ChangesTo(second.Revert(changes)));

        var later = second.Block(Names("puppy"), Now.AddDays(1));
        var reverted = later.Revert(changes);
        Assert.Null(Apply(reverted, "puppy"));
        Assert.Equal("dog", Apply(reverted, "doggy"));
        Assert.Equal("dog", Apply(reverted, "dog"));
    }

    [Fact]
    public void ChangesTo_SeesANewSpellingOfTheTarget()
    {
        var before = Merge(TagRuleSet.Empty, "dog", "puppy");

        var change = Assert.Single(before.ChangesTo(Merge(before, "Dog", "puppy")));

        Assert.Equal("Dog", change.After!.Target!.Value);
    }

    private static TagRuleSet Merge(TagRuleSet rules, string target, params string[] sources) => rules.Merge(Names(sources), TagName.From(target), null, Now);

    private static TagName[] Names(params string[] names) => [.. names.Select(TagName.From)];

    private static string? Apply(TagRuleSet rules, string tag) => rules.Apply(TagName.From(tag))?.Tag.Value;
}
