using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediatR;

namespace MediaFileClassifier.UseCases.Tags.ChangeTagRules;

/// <summary>
/// Gets the tag rules of the open library, for the Rules tab and the hint in the tag boxes (D1180).
/// </summary>
public sealed record GetTagRulesQuery : IRequest<TagRuleSet>;

/// <summary>
/// Adds a merge rule or a block by hand (D1182). It changes no item. If an item shows the tag, the page opens the merge or
/// delete dialog instead.
/// </summary>
/// <param name="Source">The tag as typed.</param>
/// <param name="Target">The name it becomes, as typed; <see langword="null"/> to block it.</param>
public sealed record AddTagRuleCommand(string Source, string? Target) : IRequest<TagRuleResult>;

/// <summary>
/// Removes the rules of tags. It changes no item.
/// </summary>
/// <param name="Sources">The tags the rules are for.</param>
public sealed record RemoveTagRulesCommand(IReadOnlyList<TagName> Sources) : IRequest<TagRuleResult>;

/// <summary>
/// Takes back an added or removed rule. A rule that was changed again since stays.
/// </summary>
/// <param name="Changes">What <see cref="AddTagRuleCommand"/> or <see cref="RemoveTagRulesCommand"/> returned.</param>
public sealed record RevertTagRulesCommand(IReadOnlyList<TagRuleChange> Changes) : IRequest<TagRuleResult>;

/// <summary>
/// What a change of the rules did.
/// </summary>
/// <param name="Changes">The changed rules, for <see cref="RevertTagRulesCommand"/>; empty if nothing changed.</param>
/// <param name="Error">What is wrong with a typed name, if anything. Then nothing changed.</param>
public sealed record TagRuleResult(IReadOnlyList<TagRuleChange> Changes, MetadataValidationError? Error = null);

/// <summary>
/// Handles <see cref="GetTagRulesQuery"/>, <see cref="AddTagRuleCommand"/>, <see cref="RemoveTagRulesCommand"/> and
/// <see cref="RevertTagRulesCommand"/>.
/// </summary>
/// <param name="session">The open library.</param>
/// <param name="clock">The clock.</param>
public sealed class ChangeTagRulesHandler(ILibrarySession session, TimeProvider clock) :
    IRequestHandler<GetTagRulesQuery, TagRuleSet>,
    IRequestHandler<AddTagRuleCommand, TagRuleResult>,
    IRequestHandler<RemoveTagRulesCommand, TagRuleResult>,
    IRequestHandler<RevertTagRulesCommand, TagRuleResult>
{
    /// <inheritdoc />
    public async Task<TagRuleSet> Handle(GetTagRulesQuery request, CancellationToken cancellationToken) =>
        session.Current is { } library ? await library.TagRules.GetAsync(cancellationToken).ConfigureAwait(false) : TagRuleSet.Empty;

    /// <inheritdoc />
    public async Task<TagRuleResult> Handle(AddTagRuleCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var (source, error) = MetadataValidator.CleanTag(request.Source);
        var target = string.Empty;
        if (error is null && request.Target is not null)
        {
            (target, error) = MetadataValidator.CleanTag(request.Target);
        }

        if (error is not null)
        {
            return new TagRuleResult([], error);
        }

        var names = new[] { TagName.From(source) };
        var now = clock.GetUtcNow();
        return await ChangeAsync(
            rules => request.Target is null ? rules.Block(names, now) : rules.Merge(names, TagName.From(target), null, now), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<TagRuleResult> Handle(RemoveTagRulesCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ChangeAsync(rules => rules.Remove(request.Sources), cancellationToken);
    }

    /// <inheritdoc />
    public Task<TagRuleResult> Handle(RevertTagRulesCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ChangeAsync(rules => rules.Revert(request.Changes), cancellationToken);
    }

    private async Task<TagRuleResult> ChangeAsync(Func<TagRuleSet, TagRuleSet> change, CancellationToken cancellationToken) =>
        new(session.Current is { } library ? await library.TagRules.UpdateAsync(change, cancellationToken).ConfigureAwait(false) : []);
}
