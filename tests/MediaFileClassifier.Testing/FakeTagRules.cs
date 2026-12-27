using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.Testing;

/// <summary>
/// Tag rules in memory.
/// </summary>
public sealed class FakeTagRules : ITagRuleRepository
{
    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <summary>
    /// Gets or sets the rules.
    /// </summary>
    public TagRuleSet Rules { get; set; } = TagRuleSet.Empty;

    /// <inheritdoc />
    public Task<TagRuleSet> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(Rules);

    /// <inheritdoc />
    public Task<IReadOnlyList<TagRuleChange>> UpdateAsync(Func<TagRuleSet, TagRuleSet> change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);

        var before = Rules;
        Rules = change(before);
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(before.ChangesTo(Rules));
    }
}
