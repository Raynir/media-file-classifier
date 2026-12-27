using MediaFileClassifier.Domain.Metadata;

namespace MediaFileClassifier.Domain.Tags;

/// <summary>
/// The tag rules of a library, one per name at most. Merges are kept flat: after puppy → dog and dog → animal, puppy
/// leads to animal. Instances never change; a change gives a new set.
/// </summary>
public sealed class TagRuleSet
{
    private readonly Dictionary<TagName, TagRule> rules;

    /// <summary>
    /// Initializes a new instance of the <see cref="TagRuleSet"/> class.
    /// </summary>
    /// <param name="rules">The rules, one per name.</param>
    public TagRuleSet(IEnumerable<TagRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        this.rules = rules.ToDictionary(rule => rule.Source);
    }

    /// <summary>
    /// Gets the set without rules.
    /// </summary>
    public static TagRuleSet Empty { get; } = new([]);

    /// <summary>
    /// Gets the rules, in no particular order.
    /// </summary>
    public IReadOnlyCollection<TagRule> Rules => rules.Values;

    /// <summary>
    /// Gets the rule of a name.
    /// </summary>
    /// <param name="source">The name.</param>
    /// <returns>The rule, or <see langword="null"/>.</returns>
    public TagRule? Find(TagName source) => rules.GetValueOrDefault(source);

    /// <summary>
    /// Applies the rules to a tag that didn't come from the user.
    /// </summary>
    /// <param name="tag">The tag.</param>
    /// <param name="otherForm">Its written other-language form, if any.</param>
    /// <returns>The tag to store with its written other-language form, or <see langword="null"/> when it's blocked. A tag
    /// that gets another name also gets that name's form.</returns>
    public (TagName Tag, string? OtherForm)? Apply(TagName tag, string? otherForm = null)
    {
        ArgumentNullException.ThrowIfNull(tag);

        if (!rules.TryGetValue(tag, out var rule))
        {
            return (tag, otherForm);
        }

        // Rules are stored with their last name, but taking one back can leave a chain, or even a circle.
        var passed = new HashSet<TagName> { tag };
        while (rule.Target is { } name && rules.TryGetValue(name, out var next) && passed.Add(name))
        {
            rule = next;
        }

        // Blocking a name blocks what leads to it. The merge rule stays, so it works again after unblocking.
        return rule.Target is not { } target ? null : target == tag ? (target, otherForm) : (target, rule.OtherForm);
    }

    /// <summary>
    /// Applies the rules to the tags of an AI run. Tags that end up with the same name become one.
    /// </summary>
    /// <param name="tags">The run's tags.</param>
    /// <returns>The tags to store.</returns>
    public IReadOnlyCollection<TagAssignment> Apply(IReadOnlyCollection<TagAssignment> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        if (rules.Count == 0 || !tags.Any(tag => rules.ContainsKey(tag.Tag)))
        {
            return tags;
        }

        // Tags without a rule come first, so a merged one never takes the place of the target the run gave itself.
        var result = new Dictionary<TagName, TagAssignment>();
        foreach (var tag in tags.Where(tag => !rules.ContainsKey(tag.Tag)).Concat(tags.Where(tag => rules.ContainsKey(tag.Tag))))
        {
            if (Apply(tag.Tag) is { } applied)
            {
                result.TryAdd(applied.Tag, applied.Tag.Value == tag.Tag.Value ? tag : tag.Renamed(applied.Tag, applied.OtherForm));
            }
        }

        return [.. result.Values];
    }

    /// <summary>
    /// Adds the rules of a merge or rename. Rules that led to a source now lead to the target, and the target's own rule
    /// goes, unless it's blocked: so renaming a tag back removes the rule.
    /// </summary>
    /// <param name="sources">The names that become the target. The target itself is among them only to change its spelling.</param>
    /// <param name="target">The target.</param>
    /// <param name="otherForm">The target's written other-language form, if any.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The new rules.</returns>
    public TagRuleSet Merge(IReadOnlyCollection<TagName> sources, TagName target, string? otherForm, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(target);

        var changed = new Dictionary<TagName, TagRule>(rules);
        var from = sources.ToHashSet();
        if (changed.TryGetValue(target, out var own) && !own.IsBlock)
        {
            changed.Remove(target);
        }

        foreach (var rule in rules.Values.Where(rule => rule.Target is { } old && from.Contains(old) && rule.Source != target))
        {
            changed[rule.Source] = rule with { Target = target, OtherForm = otherForm };
        }

        foreach (var source in sources)
        {
            if (source != target)
            {
                changed[source] = new TagRule(source, target, now) { OtherForm = otherForm };
            }
            else if (source.Value != target.Value && !changed.ContainsKey(target))
            {
                changed[target] = new TagRule(source, target, now) { OtherForm = otherForm };
            }
        }

        return new TagRuleSet(changed.Values);
    }

    /// <summary>
    /// Blocks names. A merge rule of a blocked name is replaced.
    /// </summary>
    /// <param name="names">The names.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The new rules.</returns>
    public TagRuleSet Block(IReadOnlyCollection<TagName> names, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(names);

        var changed = new Dictionary<TagName, TagRule>(rules);
        foreach (var name in names.Where(name => Find(name) is not { IsBlock: true }))
        {
            changed[name] = new TagRule(name, null, now);
        }

        return new TagRuleSet(changed.Values);
    }

    /// <summary>
    /// Removes the rules of names.
    /// </summary>
    /// <param name="names">The names.</param>
    /// <returns>The new rules.</returns>
    public TagRuleSet Remove(IReadOnlyCollection<TagName> names)
    {
        ArgumentNullException.ThrowIfNull(names);

        return new TagRuleSet(rules.Values.Where(rule => !names.Contains(rule.Source)));
    }

    /// <summary>
    /// Takes a change back. Names whose rule was changed again since keep it.
    /// </summary>
    /// <param name="changes">The change.</param>
    /// <returns>The new rules.</returns>
    public TagRuleSet Revert(IReadOnlyCollection<TagRuleChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);

        var changed = new Dictionary<TagName, TagRule>(rules);
        foreach (var change in changes.Where(change => IsSame(Find(change.Source), change.After)))
        {
            if (change.Before is { } before)
            {
                changed[change.Source] = before;
            }
            else
            {
                changed.Remove(change.Source);
            }
        }

        return new TagRuleSet(changed.Values);
    }

    /// <summary>
    /// Compares this set with a later one.
    /// </summary>
    /// <param name="after">The later set.</param>
    /// <returns>The rules that differ.</returns>
    public IReadOnlyList<TagRuleChange> ChangesTo(TagRuleSet after)
    {
        ArgumentNullException.ThrowIfNull(after);

        return
        [
            .. rules.Keys.Union(after.rules.Keys)
                .Select(source => new TagRuleChange(source, Find(source), after.Find(source)))
                .Where(change => !IsSame(change.Before, change.After)),
        ];
    }

    // Tag names compare without case, but a rule can change only the spelling. Stored times have milliseconds.
    private static bool IsSame(TagRule? first, TagRule? second) =>
        first is null || second is null
            ? first is null && second is null
            : first.Source == second.Source && first.Target?.Value == second.Target?.Value && first.OtherForm == second.OtherForm
                && first.CreatedAt.ToUnixTimeMilliseconds() == second.CreatedAt.ToUnixTimeMilliseconds();
}
