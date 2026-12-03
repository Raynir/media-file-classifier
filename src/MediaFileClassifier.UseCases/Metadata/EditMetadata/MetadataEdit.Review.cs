using MediaFileClassifier.Domain.Metadata;

namespace MediaFileClassifier.UseCases.Metadata.EditMetadata;

/// <summary>
/// The metadata parts of the review actions Accept and Reject (E08-S03-T01, T02, D021).
/// </summary>
public abstract partial record MetadataEdit
{
    /// <summary>
    /// Confirms every effective AI value and tag of the item (Accept): each becomes user-owned with origin Accepted and a
    /// reference to its run, so a later re-analysis that differs gives a suggestion instead of replacing it (D020).
    /// </summary>
    public sealed record AcceptAiResults : MetadataEdit
    {
        internal override bool ChangesEverything => true;

        internal override bool ApplyTo(ItemMetadata metadata, DateTimeOffset now) => metadata.AcceptAll(now);
    }

    /// <summary>
    /// Rejects every active AI run of the item (Reject): its AI text and tags stop being effective, and the item leaves
    /// the review queue. User values and the embedding stay, so the item is still found by semantic search.
    /// </summary>
    public sealed record RejectAiResults : MetadataEdit
    {
        internal override bool ChangesEverything => true;

        internal override bool ApplyTo(ItemMetadata metadata, DateTimeOffset now) => metadata.RejectActiveRuns(now);
    }
}
