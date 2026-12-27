using MediaFileClassifier.Domain.Tags;

namespace MediaFileClassifier.Infrastructure.Abstractions.Repositories;

/// <summary>
/// The tag rules of a library (E07-S05-T03, D1178). A change affects only AI results and file keywords stored from then on.
/// Storing an analysis run applies them once more in its own write, so a run that was analyzed before a change follows it too.
/// </summary>
public interface ITagRuleRepository
{
    /// <summary>
    /// Raised after rules changed, also by a tag operation, on the writing thread.
    /// </summary>
    event EventHandler? Changed;

    /// <summary>
    /// Gets the rules.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The rules.</returns>
    Task<TagRuleSet> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Changes the rules in one write.
    /// </summary>
    /// <param name="change">The change, e.g. <c>rules =&gt; rules.Remove(names)</c>. It runs on the writer.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What changed, for taking it back with <see cref="TagRuleSet.Revert"/>.</returns>
    Task<IReadOnlyList<TagRuleChange>> UpdateAsync(Func<TagRuleSet, TagRuleSet> change, CancellationToken cancellationToken = default);
}
