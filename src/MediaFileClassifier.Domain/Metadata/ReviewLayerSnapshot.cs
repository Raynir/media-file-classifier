using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;

namespace MediaFileClassifier.Domain.Metadata;

/// <summary>
/// What a review action can change of one item's metadata (E08-S03-T04): the user's layer, and the rejection of its
/// active runs (Reject rejects them, Accept takes a rejection back). Taken before the action, written back by its undo.
/// </summary>
/// <param name="UserLayer">The user's field values, tags, tombstones and suggestions.</param>
/// <param name="RunRejections">Each active run, with when it was rejected or <see langword="null"/> if it wasn't.</param>
public sealed record ReviewLayerSnapshot(
    UserLayerSnapshot UserLayer,
    IReadOnlyDictionary<Id<AnalysisRun>, DateTimeOffset?> RunRejections);
