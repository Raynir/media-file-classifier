using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.History;

namespace MediaFileClassifier.UseCases.Tags.Operations;

/// <summary>
/// How far the running tag operation is.
/// </summary>
/// <param name="OperationId">The operation.</param>
/// <param name="IsUndo">Whether it's being undone.</param>
/// <param name="Done">Items done. An operation counts the items that showed the tag, an undo every item it goes through.</param>
/// <param name="Total">All items.</param>
public sealed record TagOperationProgress(Id<MetadataOperation> OperationId, bool IsUndo, int Done, int Total);
