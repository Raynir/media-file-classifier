using System.Security.Cryptography;
using System.Text;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;

namespace MediaFileClassifier.Domain.Metadata.History;

/// <summary>
/// The operation a metadata write belongs to. Every write path takes one, and the log keeps one entry for it with a
/// change per item and field or tag below (E07-S07). Writes with the same operation, such as the batches of a bulk
/// edit, share the entry; an operation that changes nothing visible leaves none.
/// </summary>
/// <param name="Kind">What the operation is.</param>
public sealed record MetadataOperation(MetadataOperationKind Kind)
{
    /// <summary>
    /// Gets the operation's ID. A stopped operation that continues later uses the same ID again.
    /// </summary>
    public Id<MetadataOperation> Id { get; init; } = Id<MetadataOperation>.New();

    /// <summary>
    /// Gets the job that ran it, if any.
    /// </summary>
    public Id<ProcessingJob>? JobId { get; init; }

    /// <summary>
    /// Gets the names its title needs.
    /// </summary>
    public MetadataOperationDetail? Detail { get; init; }

    /// <summary>
    /// Gets the logged operation this one undoes.
    /// </summary>
    public Id<MetadataOperation>? Undoes { get; init; }

    /// <summary>
    /// Gets a value indicating whether the log keeps every stored row of the changed tags, for an operation that
    /// rewrites AI and file tags as well as the user's (D1171).
    /// </summary>
    public bool KeepsTagLayers { get; init; } = Kind is MetadataOperationKind.TagRename or MetadataOperationKind.TagMerge or MetadataOperationKind.TagDelete;

    /// <summary>
    /// Creates the operation of an edit in the editor or the bulk editor.
    /// </summary>
    /// <param name="itemCount">The number of items the user edits.</param>
    /// <returns>The operation.</returns>
    public static MetadataOperation Edit(int itemCount) => new(itemCount > 1 ? MetadataOperationKind.BulkEdit : MetadataOperationKind.Edit);

    /// <summary>
    /// Creates the operation that undoes another one of this session, which the caller doesn't know by its ID.
    /// </summary>
    /// <param name="undone">What is undone.</param>
    /// <returns>The operation.</returns>
    public static MetadataOperation UndoOf(MetadataOperationKind undone) =>
        new(MetadataOperationKind.Undo) { Detail = new MetadataOperationDetail { UndoneKind = undone } };

    /// <summary>
    /// Creates the operation of an analysis run. The runs of one analyzer and model in one job share it.
    /// </summary>
    /// <param name="run">The run.</param>
    /// <param name="jobId">The job, or <see langword="null"/> when the run belongs to none.</param>
    /// <returns>The operation.</returns>
    public static MetadataOperation Analysis(AnalysisRun run, Id<ProcessingJob>? jobId)
    {
        ArgumentNullException.ThrowIfNull(run);

        var operation = new MetadataOperation(MetadataOperationKind.Analysis)
        {
            JobId = jobId,
            Detail = new MetadataOperationDetail { Analyzer = run.Analyzer, ModelId = run.ModelId.ToString(), ModelVersion = run.ModelVersion },
        };
        return jobId is not { } job
            ? operation
            : operation with
            {
                // Derived, so the job finds its entry again after a restart.
                Id = new Id<MetadataOperation>(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{job}|{run.Analyzer}|{run.ModelId}")).AsSpan(0, 16))),
            };
    }
}

/// <summary>
/// The names an operation's title shows, kept with the log because what they name can be renamed or deleted later.
/// </summary>
public sealed record MetadataOperationDetail
{
    /// <summary>
    /// Gets the name of what changed: the tag or custom field, or the library or sidecar an import came from.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// Gets the new name of a renamed tag, or the tag others were merged into.
    /// </summary>
    public string? NewName { get; init; }

    /// <summary>
    /// Gets the analyzer of an analysis.
    /// </summary>
    public string? Analyzer { get; init; }

    /// <summary>
    /// Gets the ID of the model registration of an analysis.
    /// </summary>
    public string? ModelId { get; init; }

    /// <summary>
    /// Gets the model version of an analysis.
    /// </summary>
    public string? ModelVersion { get; init; }

    /// <summary>
    /// Gets the kind of the operation an undo put back.
    /// </summary>
    public MetadataOperationKind? UndoneKind { get; init; }

    /// <summary>
    /// Gets what else an undo needs, in a form its feature chooses, such as a deleted custom field's definition.
    /// </summary>
    public string? Data { get; init; }
}
