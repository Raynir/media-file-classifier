using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;

namespace MediaFileClassifier.Ui.Tests.Details;

/// <summary>
/// Tag rules and operations for the editors' fake senders.
/// </summary>
internal static class TagHintRules
{
    public static TagRuleSet PuppyIntoDog() => Rules("puppy", "dog");

    public static TagRuleSet Rules(string source, string target) =>
        new([new TagRule(TagName.From(source), TagName.From(target), DateTimeOffset.UnixEpoch)]);

    public static TagOperation Operation(MetadataOperationKind kind, string source, string target) => new()
    {
        Kind = kind,
        Sources = [TagName.From(source)],
        Target = TagName.From(target),
        State = TagOperationState.Completed,
    };
}
