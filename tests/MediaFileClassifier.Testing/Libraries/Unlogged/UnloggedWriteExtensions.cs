using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Transcripts;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.Testing.Libraries.Unlogged;

/// <summary>
/// Metadata writes for tests that aren't about the edit history (E07-S07). The app names the operation at every write;
/// these log an edit or an analysis outside any job. The
/// test projects import the namespace globally.
/// </summary>
public static class UnloggedWriteExtensions
{
    extension(IItemMetadataRepository repository)
    {
        /// <inheritdoc cref="IItemMetadataRepository.UpdateAsync{TResult}" />
        public Task<(ItemMetadata Metadata, TResult Result)> UpdateAsync<TResult>(
            Id<MediaItem> itemId,
            Func<ItemMetadata, TResult> change,
            CancellationToken cancellationToken = default) =>
            repository.UpdateAsync(itemId, new MetadataOperation(MetadataOperationKind.Edit), change, cancellationToken);

        /// <inheritdoc cref="IItemMetadataRepository.UpdateAsync(Id{MediaItem}, MetadataOperation, Action{ItemMetadata}, CancellationToken)" />
        public Task<ItemMetadata> UpdateAsync(Id<MediaItem> itemId, Action<ItemMetadata> change, CancellationToken cancellationToken = default) =>
            repository.UpdateAsync(itemId, new MetadataOperation(MetadataOperationKind.Edit), change, cancellationToken);

        /// <inheritdoc cref="IItemMetadataRepository.UpdateManyAsync" />
        public Task<IReadOnlyList<Id<MediaItem>>> UpdateManyAsync(
            IReadOnlyCollection<Id<MediaItem>> itemIds,
            Func<ItemMetadata, bool> change,
            Action<IReadOnlyList<Id<MediaItem>>>? written = null,
            CancellationToken cancellationToken = default) =>
            repository.UpdateManyAsync(itemIds, MetadataOperation.Edit(itemIds.Count), change, written, cancellationToken);

        /// <inheritdoc cref="IItemMetadataRepository.AddTagAsync" />
        public Task AddTagAsync(IReadOnlyCollection<Id<MediaItem>> itemIds, TagName tag, CancellationToken cancellationToken = default) =>
            repository.AddTagAsync(itemIds, MetadataOperation.Edit(itemIds.Count), tag, cancellationToken);

        /// <inheritdoc cref="IItemMetadataRepository.RemoveTagAsync" />
        public Task RemoveTagAsync(IReadOnlyCollection<Id<MediaItem>> itemIds, TagName tag, CancellationToken cancellationToken = default) =>
            repository.RemoveTagAsync(itemIds, MetadataOperation.Edit(itemIds.Count), tag, cancellationToken);

        /// <inheritdoc cref="IItemMetadataRepository.RemoveAiResultsAsync" />
        public Task RemoveAiResultsAsync(IReadOnlyCollection<Id<MediaItem>> itemIds, CancellationToken cancellationToken = default) =>
            repository.RemoveAiResultsAsync(itemIds, new MetadataOperation(MetadataOperationKind.AiResultsRemoved), cancellationToken);
    }

    extension(IAnalyzerStateRepository repository)
    {
        /// <inheritdoc cref="IAnalyzerStateRepository.ApplyRunAsync" />
        public Task<RunApplication> ApplyRunAsync(
            AnalysisRun run,
            IReadOnlyCollection<AiFieldValue> values,
            IReadOnlyCollection<TagAssignment> tags,
            int retainedPreviousRuns,
            AnalyzerState state,
            CancellationToken cancellationToken = default) =>
            repository.ApplyRunAsync(run, values, tags, retainedPreviousRuns, state, null, cancellationToken);

        /// <inheritdoc cref="IAnalyzerStateRepository.StoreTranscriptRunAsync" />
        public Task<RunApplication> StoreTranscriptRunAsync(
            AnalysisRun run,
            IReadOnlyCollection<AiFieldValue> values,
            int retainedPreviousRuns,
            AnalyzerState state,
            ItemTranscript transcript,
            bool staged,
            CancellationToken cancellationToken = default) =>
            repository.StoreTranscriptRunAsync(run, values, retainedPreviousRuns, state, transcript, staged, null, cancellationToken);
    }

    extension(IMediaItemRepository repository)
    {
        /// <inheritdoc cref="IMediaItemRepository.ReviewAsync" />
        public Task<IReadOnlyList<Id<MediaItem>>> ReviewAsync(
            IReadOnlyCollection<Id<MediaItem>> ids,
            Func<ItemMetadata, bool> change,
            ReviewOutcome outcome,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            repository.ReviewAsync(ids, new MetadataOperation(MetadataOperationKind.Review), change, outcome, now, cancellationToken: cancellationToken);
    }

    extension(ILibraryPackageMerger merger)
    {
        /// <inheritdoc cref="ILibraryPackageMerger.MergeAsync" />
        public Task<PackageMergeResult> MergeAsync(
            string packagePath,
            IReadOnlyList<PackageMergePair> pairs,
            PackageMergeOptions? options = null,
            IProgress<int>? progress = null,
            CancellationToken cancellationToken = default) =>
            merger.MergeAsync(packagePath, pairs, new MetadataOperation(MetadataOperationKind.Import), options, progress, cancellationToken);

        /// <inheritdoc cref="ILibraryPackageMerger.TakeIncomingAsync" />
        public Task<IReadOnlyList<Id<MediaItem>>> TakeIncomingAsync(IReadOnlyList<PackageMergeConflict> conflicts, CancellationToken cancellationToken = default) =>
            merger.TakeIncomingAsync(conflicts, new MetadataOperation(MetadataOperationKind.Import), cancellationToken);
    }
}
