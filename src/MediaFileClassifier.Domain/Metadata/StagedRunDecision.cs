namespace MediaFileClassifier.Domain.Metadata;

/// <summary>
/// The user's choices on a staged run's comparison (E08-S06-T03): each changed field and tag is approved or kept.
/// </summary>
/// <param name="ApprovedFields">Fields whose new value is approved.</param>
/// <param name="KeptFields">Fields that keep their current value.</param>
/// <param name="ApprovedTags">Tag changes that are approved.</param>
/// <param name="KeptTags">Tags that stay as they are.</param>
public sealed record StagedRunDecision(
    IReadOnlyCollection<DescriptiveField> ApprovedFields,
    IReadOnlyCollection<DescriptiveField> KeptFields,
    IReadOnlyCollection<TagName> ApprovedTags,
    IReadOnlyCollection<TagName> KeptTags);
