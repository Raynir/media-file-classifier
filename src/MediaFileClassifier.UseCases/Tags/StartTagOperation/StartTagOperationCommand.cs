using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Tags.Operations;
using MediatR;

namespace MediaFileClassifier.UseCases.Tags.StartTagOperation;

/// <summary>
/// Renames or merges tags in the whole library (E07-S05-T02, D1175). It's a rename when one tag gets a name no item shows
/// yet, or only another spelling. Every item is changed in the background, one operation after another.
/// </summary>
/// <param name="Sources">The tags to rename or merge. The target may be among them: a merge keeps that one.</param>
/// <param name="Target">The new name as typed.</param>
public sealed record MergeTagsCommand(IReadOnlyList<TagName> Sources, string Target) : IRequest<TagOperationResult>;

/// <summary>
/// Deletes tags from every item, whatever their source (D1176).
/// </summary>
/// <param name="Tags">The tags.</param>
/// <param name="Block">Whether AI results and file keywords may not bring them back.</param>
public sealed record DeleteTagsCommand(IReadOnlyList<TagName> Tags, bool Block) : IRequest<TagOperationResult>;

/// <summary>
/// Handles <see cref="MergeTagsCommand"/> and <see cref="DeleteTagsCommand"/>.
/// </summary>
/// <param name="requests">Stores and queues the operation.</param>
/// <param name="clock">The clock.</param>
public sealed class StartTagOperationCommandHandler(TagOperationRequests requests, TimeProvider clock)
    : IRequestHandler<MergeTagsCommand, TagOperationResult>, IRequestHandler<DeleteTagsCommand, TagOperationResult>
{
    /// <inheritdoc />
    public Task<TagOperationResult> Handle(MergeTagsCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var (name, error) = MetadataValidator.CleanTag(request.Target);
        if (error is not null)
        {
            return Task.FromResult(new TagOperationResult(TagOperationOutcome.InvalidName, Error: error));
        }

        // The target stays among the sources only when its spelling changes.
        var target = TagName.From(name);
        var sources = request.Sources.Distinct().Where(source => source.Value != target.Value).ToList();
        if (sources.Count == 0)
        {
            return Task.FromResult(new TagOperationResult(TagOperationOutcome.NothingToDo));
        }

        return requests.AskAsync(
            async library =>
            {
                var isRename = sources.Count == 1 && request.Sources.Distinct().Count() == 1
                    && (sources[0] == target || (await library.Tags.CountItemsAsync([target], cancellationToken).ConfigureAwait(false)).Items == 0);
                var now = clock.GetUtcNow();
                var operation = new TagOperation
                {
                    Kind = isRename ? MetadataOperationKind.TagRename : MetadataOperationKind.TagMerge,
                    Sources = sources,
                    Target = target,
                    Waiting = TagOperationAction.Run,
                    CreatedAt = now,
                    ChangedAt = now,
                };
                await library.TagOperations.AddAsync(operation, cancellationToken).ConfigureAwait(false);
                return operation.OperationId;
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<TagOperationResult> Handle(DeleteTagsCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Tags.Count == 0)
        {
            return Task.FromResult(new TagOperationResult(TagOperationOutcome.NothingToDo));
        }

        return requests.AskAsync(
            async library =>
            {
                var now = clock.GetUtcNow();
                var operation = new TagOperation
                {
                    Kind = MetadataOperationKind.TagDelete,
                    Sources = [.. request.Tags.Distinct()],
                    Blocks = request.Block,
                    Waiting = TagOperationAction.Run,
                    CreatedAt = now,
                    ChangedAt = now,
                };
                await library.TagOperations.AddAsync(operation, cancellationToken).ConfigureAwait(false);
                return operation.OperationId;
            },
            cancellationToken);
    }
}
