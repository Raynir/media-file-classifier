using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Embeddings;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Transcripts;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Search;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;

/// <content>
/// What was read from the file and computed from it: technical metadata, keyframes, transcripts and embeddings, and the
/// analyzer states that keep imported results from being analysed again (DNEW-6).
/// </content>
internal sealed partial class LibraryPackageMerger
{
    private sealed partial class Merge
    {
        private readonly List<Id<ModelRegistration>> embeddingModels = [];
        private readonly List<string> unavailableModels = [];
        private readonly List<Id<MediaItem>> itemsWithNewKeyframes = [];

        // Embeddings come in only for installed models (D934); the names of the others go to the report.
        private void LoadEmbeddingModels()
        {
            foreach (var id in rows.ReadEmbeddingModels())
            {
                if (!packageModels.TryGetValue(id, out var model))
                {
                    continue;
                }

                if (options.IsInstalled(FindModel(model) ?? model))
                {
                    embeddingModels.Add(id);
                }
                else
                {
                    unavailableModels.Add(model.ModelName);
                }
            }
        }

        private async Task MergeTechnicalMetadataAsync(PackageMergePair pair, ItemChange change, CancellationToken cancellationToken)
        {
            var target = pair.TargetItemId;
            if (await db.TechnicalMetadata.AnyAsync(metadata => metadata.ItemId == target, cancellationToken).ConfigureAwait(false)
                || rows.ReadTechnicalMetadata(pair.PackageItemId, target) is not { } incoming)
            {
                return;
            }

            db.TechnicalMetadata.Add(incoming);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            db.ChangeTracker.Clear();
            change.Add(true, PackageItemChangeKinds.Technical);
        }

        // The library item's keyframes by index, after adding the package's when it had none.
        private async Task<Dictionary<int, Id<Keyframe>>> MergeKeyframesAsync(PackageMergePair pair, ItemChange change, CancellationToken cancellationToken)
        {
            var target = pair.TargetItemId;
            var incoming = rows.ReadKeyframes(pair.PackageItemId, target);
            if (incoming.Count == 0)
            {
                // No incoming embedding refers to a keyframe either.
                return [];
            }

            var own = await db.Keyframes.AsNoTracking().Where(keyframe => keyframe.ItemId == target)
                .ToDictionaryAsync(keyframe => keyframe.Index, keyframe => keyframe.Id, cancellationToken).ConfigureAwait(false);
            if (own.Count > 0)
            {
                return own;
            }

            var ids = incoming.ConvertAll(keyframe => keyframe.Id);
            var taken = await db.Keyframes.Where(keyframe => ids.Contains(keyframe.Id)).Select(keyframe => keyframe.Id)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var added = incoming.ConvertAll(keyframe => new Keyframe(
                taken.Contains(keyframe.Id) ? Id<Keyframe>.New() : keyframe.Id,
                target,
                keyframe.Index,
                keyframe.Timestamp,
                keyframe.FrameNumber,
                keyframe.PerceptualHash));
            db.Keyframes.AddRange(added);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            db.ChangeTracker.Clear();
            change.Add(true, PackageItemChangeKinds.Technical);
            itemsWithNewKeyframes.Add(target);
            return added.ToDictionary(keyframe => keyframe.Index, keyframe => keyframe.Id);
        }

        // A transcript comes with its run, or not at all.
        private async Task MergeTranscriptAsync(
            PackageMergePair pair,
            Dictionary<Id<AnalysisRun>, Id<AnalysisRun>> appliedRuns,
            CancellationToken cancellationToken)
        {
            if (appliedRuns.Count == 0
                || rows.ReadTranscript(pair.PackageItemId, pair.TargetItemId, ref skipped) is not { } incoming
                || !appliedRuns.TryGetValue(incoming.RunId, out var runId))
            {
                return;
            }

            var transcript = new Transcript(pair.TargetItemId, runId, incoming.Kind, incoming.Language, incoming.CreatedAt);
            await TranscriptSegmentIndex.ReplaceAsync(db, new ItemTranscript(transcript, incoming.Segments), cancellationToken).ConfigureAwait(false);
        }

        // Returns whether embeddings of the search model came in.
        private async Task<bool> MergeEmbeddingsAsync(
            PackageMergePair pair,
            Dictionary<int, Id<Keyframe>> keyframes,
            ItemChange change,
            CancellationToken cancellationToken)
        {
            if (embeddingModels.Count == 0)
            {
                return false;
            }

            var target = pair.TargetItemId;
            var isSearchable = false;
            var own = await db.Embeddings.Where(embedding => embedding.ItemId == target).Select(embedding => embedding.ModelId).Distinct()
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var packageModel in embeddingModels)
            {
                var incoming = rows.ReadEmbeddings(pair.PackageItemId, packageModel, ref skipped);
                if (incoming.Count == 0
                    || await MapModelAsync(packageModel, cancellationToken).ConfigureAwait(false) is not { } modelId
                    || own.Contains(modelId))
                {
                    // The library's own embeddings come from the local file.
                    continue;
                }

                var model = targetModels.First(registration => registration.Id == modelId);
                var embeddings = new List<Embedding>();
                foreach (var embedding in incoming)
                {
                    Id<Keyframe>? keyframeId = null;
                    if (embedding.IsOfKeyframe)
                    {
                        if (embedding.KeyframeIndex is not { } index || !keyframes.TryGetValue(index, out var keyframe))
                        {
                            continue;
                        }

                        keyframeId = keyframe;
                    }

                    if (model.EmbeddingDimension is { } dimension && dimension != embedding.Vector.Length)
                    {
                        // Not comparable with the model's other vectors, whatever the registration says.
                        skipped++;
                        continue;
                    }

                    embeddings.Add(new Embedding(
                        Id<Embedding>.New(), target, modelId, embedding.Kind, keyframeId, embedding.Vector.Length, embedding.Vector, embedding.CreatedAt));
                }

                if (embeddings.Count == 0
                    || (await EmbeddingRepository.WriteAsync(db, [new ItemEmbeddings(target, modelId, embeddings)], false, cancellationToken).ConfigureAwait(false)).Count == 0)
                {
                    continue;
                }

                own.Add(modelId);
                Commit.Embeddings.Add((target, modelId));
                change.Add(true, PackageItemChangeKinds.Embeddings);
                isSearchable |= options.IsSearchModel?.Invoke(model) == true;
            }

            return isSearchable;
        }

        private async Task SetAnalyzerStatesAsync(
            Id<MediaItem> target,
            ItemMetadata metadata,
            IReadOnlyCollection<Id<AnalysisRun>> appliedRuns,
            bool hasSearchEmbedding,
            CancellationToken cancellationToken)
        {
            var states = metadata.Runs.Where(run => appliedRuns.Contains(run.Id))
                .Select(run => AnalyzerState.Done(target, run.Analyzer, run.Id, now))
                .ToList();
            if (hasSearchEmbedding)
            {
                states.Add(AnalyzerState.Done(target, AnalyzerKeys.Embedding, null, now));
            }

            if (states.Count > 0)
            {
                await AnalyzerStateRepository.ReplaceAsync(db, states, cancellationToken).ConfigureAwait(false);
            }
        }

        // The merged items that search can't find by content yet (D934). None without a search model: installing one
        // makes the items wait for it as usual.
        private async Task<IReadOnlyList<Id<MediaItem>>> FindItemsToEmbedAsync(CancellationToken cancellationToken)
        {
            if (options.IsSearchModel is not { } isSearchModel)
            {
                return [];
            }

            var models = targetModels.Where(isSearchModel).Select(model => model.Id).ToList();
            var missing = new List<Id<MediaItem>>();
            foreach (var chunk in mergedItems.Values.SelectMany(targets => targets).Distinct().Chunk(MediaItemRepository.BatchSize))
            {
                missing.AddRange(await db.MediaItems.AsNoTracking()
                    .Where(item => chunk.Contains(item.Id)
                        && (item.Status == MediaItemStatus.Pending || item.Status == MediaItemStatus.Indexed || item.Status == MediaItemStatus.Error))
                    .Where(item => !db.Embeddings.Any(embedding => embedding.ItemId == item.Id && models.Contains(embedding.ModelId)))
                    .Select(item => item.Id)
                    .ToListAsync(cancellationToken).ConfigureAwait(false));
            }

            return missing;
        }
    }
}
