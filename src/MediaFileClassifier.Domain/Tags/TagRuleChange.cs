using MediaFileClassifier.Domain.Metadata;

namespace MediaFileClassifier.Domain.Tags;

/// <summary>
/// What a change did to the rule of one name, so it can be taken back.
/// </summary>
/// <param name="Source">The name.</param>
/// <param name="Before">Its rule before; <see langword="null"/> if it had none.</param>
/// <param name="After">Its rule after; <see langword="null"/> if it was removed.</param>
public sealed record TagRuleChange(TagName Source, TagRule? Before, TagRule? After);
