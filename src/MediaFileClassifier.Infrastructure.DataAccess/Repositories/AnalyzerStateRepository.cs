using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Transcripts;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.Search;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <summary>
/// Stores <see cref="AnalyzerState"/> rows. A run is applied with the same load-change-replace write as
/// <see cref="ItemMetadataRepository"/>, and the state row is replaced in that write.
/// </summary>
/// <param name="connections">Connection factory of the library.</param>
/// <param name="writer">Writer of the library.</param>
/// <param name="timeProvider">Clock for the re-analysis review reset.</param>
internal sealed class AnalyzerStateRepository(LibraryConnectionFactory connections, LibraryWriter writer, TimeProvider timeProvider) : IAnalyzerStateRepository
{
    /// <inheritdoc />
    public Task<IReadOnlyList<AnalyzerState>> GetForItemAsync(Id<MediaItem> itemId, CancellationToken cancellationToken = default) =>
        connections.ReadAsync<IReadOnlyList<AnalyzerState>>(
            async (db, token) => await db.AnalyzerStates.AsNoTracking().Where(state => state.ItemId == itemId)
                .ToListAsync(token).ConfigureAwait(false),
            cancellationToken);

    /// <inheritdoc />
    public Task SetAsync(IReadOnlyCollection<AnalyzerState> states, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(states);
        if (states.Any(state => state is null))
        {
            throw new ArgumentException("A state is missing.", nameof(states));
        }

        if (states.Count == 0)
        {
            return Task.CompletedTask;
        }

        return writer.ExecuteAsync(
            async (db, token) =>
            {
                foreach (var itemId in states.Select(state => state.ItemId).Distinct())
                {
                    await EnsureItemAsync(db, itemId, token).ConfigureAwait(false);
                }

                await ReplaceAsync(db, states, token).ConfigureAwait(false);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<Id<MediaItem>>> GetItemsAsync(string analyzer, AnalyzerStatus status, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(analyzer);

        return connections.ReadAsync<IReadOnlyList<Id<MediaItem>>>(
            async (db, token) => await db.AnalyzerStates.AsNoTracking()
                .Where(state => state.Analyzer == analyzer && state.Status == status)
                .Select(state => state.ItemId)
                .ToListAsync(token).ConfigureAwait(false),
            cancellationToken);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The models table is small, so the current models are matched in memory; each analyzer is then one query on the
    /// runs (or vectors), which reads only the item IDs.
    /// </remarks>
    public Task<OutdatedAnalysis> GetOutdatedAsync(IReadOnlyCollection<AnalyzerProvenance> current, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (current.Count == 0)
        {
            return Task.FromResult(OutdatedAnalysis.None);
        }

        return connections.ReadAsync(
            async (db, token) =>
            {
                var models = await db.Models.AsNoTracking().ToListAsync(token).ConfigureAwait(false);
                var byAnalyzer = new Dictionary<string, IReadOnlyList<Id<MediaItem>>>(StringComparer.Ordinal);
                foreach (var provenance in current.GroupBy(provenance => provenance.Analyzer, StringComparer.Ordinal).Select(group => group.Last()))
                {
                    byAnalyzer[provenance.Analyzer] = string.Equals(provenance.Analyzer, AnalyzerKeys.Embedding, StringComparison.Ordinal)
                        ? await OutdatedEmbeddingsAsync(db, CurrentModels(models, provenance), token).ConfigureAwait(false)
                        : await OutdatedRunsAsync(db, provenance, models, token).ConfigureAwait(false);
                    if (string.Equals(provenance.Analyzer, AnalyzerKeys.Transcript, StringComparison.Ordinal))
                    {
                        // Videos analysed before speech recognition was available can be transcribed now (E06-S09-T05).
                        var untranscribed = await UntranscribedVideosAsync(db, token).ConfigureAwait(false);
                        byAnalyzer[provenance.Analyzer] = [.. byAnalyzer[provenance.Analyzer], .. untranscribed];
                    }
                }

                return new OutdatedAnalysis(byAnalyzer);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public Task<RunApplication> ApplyRunAsync(
        AnalysisRun run,
        IReadOnlyCollection<AiFieldValue> values,
        IReadOnlyCollection<TagAssignment> tags,
        int retainedPreviousRuns,
        AnalyzerState state,
        Id<ProcessingJob>? jobId,
        CancellationToken cancellationToken = default) =>
        ApplyAsync(run, values, tags, retainedPreviousRuns, state, null, jobId, cancellationToken);

    /// <inheritdoc />
    public Task<RunApplication> StoreTranscriptRunAsync(
        AnalysisRun run,
        IReadOnlyCollection<AiFieldValue> values,
        int retainedPreviousRuns,
        AnalyzerState state,
        ItemTranscript transcript,
        bool staged,
        Id<ProcessingJob>? jobId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transcript);

        return staged
            ? StageAsync(run, values, [], state, transcript, cancellationToken)
            : ApplyAsync(run, values, [], retainedPreviousRuns, state, transcript, jobId, cancellationToken);
    }

    /// <inheritdoc />
    public Task<RunApplication> StageRunAsync(
        AnalysisRun run,
        IReadOnlyCollection<AiFieldValue> values,
        IReadOnlyCollection<TagAssignment> tags,
        AnalyzerState state,
        CancellationToken cancellationToken = default) =>
        StageAsync(run, values, tags, state, null, cancellationToken);

    private async Task<RunApplication> ApplyAsync(
        AnalysisRun run,
        IReadOnlyCollection<AiFieldValue> values,
        IReadOnlyCollection<TagAssignment> tags,
        int retainedPreviousRuns,
        AnalyzerState state,
        ItemTranscript? transcript,
        Id<ProcessingJob>? jobId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(tags);
        CheckState(run, state);
        CheckTranscript(run, transcript);

        var (applied, supersededStaged) = await writer.ExecuteAsync(
            async (db, token) =>
            {
                var metadata = await ItemMetadataRepository.LoadExistingAsync(db, run.ItemId, token).ConfigureAwait(false);
                var hadStaged = metadata.GetStagedRun(run.Analyzer) is not null;
                var before = MetadataSnapshot.Of(metadata);
                var rules = await TagRuleRepository.LoadAsync(db, token).ConfigureAwait(false);
                var application = metadata.ApplyRun(run, values, rules.Apply(tags), retainedPreviousRuns);
                await ItemMetadataRepository.ReplaceAsync(db, metadata, before, MetadataOperation.Analysis(run, jobId), timeProvider.GetUtcNow(), token).ConfigureAwait(false);
                await ReplaceAsync(db, [state], token).ConfigureAwait(false);
                if (transcript is not null)
                {
                    await TranscriptSegmentIndex.ReplaceAsync(db, transcript, token).ConfigureAwait(false);
                }
                if (application.EffectiveValuesChanged)
                {
                    await ReturnToReviewAsync(db, run, timeProvider.GetUtcNow(), token).ConfigureAwait(false);
                }

                return (application, hadStaged);
            },
            cancellationToken).ConfigureAwait(false);
        // A run that changes nothing effective leaves the item where it was in the review queue, but one that replaced
        // a staged run takes it out of the New suggestions queue (DNEW-B4).
        if (applied.EffectiveValuesChanged || supersededStaged)
        {
            RaiseChanged();
        }

        return applied;
    }

    /// <summary>
    /// Raises <see cref="Changed"/>, also after a library package merge, which writes the table itself.
    /// A listener's failure doesn't fail the write that already succeeded.
    /// </summary>
    internal void RaiseChanged()
    {
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Nothing to report: the next change tells the listener again.
        }
    }

    private async Task<RunApplication> StageAsync(
        AnalysisRun run,
        IReadOnlyCollection<AiFieldValue> values,
        IReadOnlyCollection<TagAssignment> tags,
        AnalyzerState state,
        ItemTranscript? transcript,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(tags);
        CheckState(run, state);
        CheckTranscript(run, transcript);

        var staged = await writer.ExecuteAsync(
            async (db, token) =>
            {
                var metadata = await ItemMetadataRepository.LoadExistingAsync(db, run.ItemId, token).ConfigureAwait(false);
                var before = MetadataSnapshot.Of(metadata);
                var rules = await TagRuleRepository.LoadAsync(db, token).ConfigureAwait(false);
                var application = metadata.StageRun(run, values, rules.Apply(tags));
                await ItemMetadataRepository.ReplaceAsync(db, metadata, before, MetadataOperation.Analysis(run, null), timeProvider.GetUtcNow(), token).ConfigureAwait(false);
                await ReplaceAsync(db, [state], token).ConfigureAwait(false);
                if (transcript is not null)
                {
                    await TranscriptSegmentIndex.ReplaceAsync(db, transcript, token).ConfigureAwait(false);
                }
                return application;
            },
            cancellationToken).ConfigureAwait(false);

        // The item joins the New suggestions queue, or stays in it with the newer staged run.
        RaiseChanged();
        return staged;
    }

    private static void CheckState(AnalysisRun run, AnalyzerState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.ItemId != run.ItemId || !string.Equals(state.Analyzer, run.Analyzer, StringComparison.Ordinal))
        {
            throw new ArgumentException($"The state must be run {run.Id}'s item and analyzer.", nameof(state));
        }
    }

    private static void CheckTranscript(AnalysisRun run, ItemTranscript? transcript)
    {
        if (transcript is not null && (transcript.Transcript.ItemId != run.ItemId || transcript.Transcript.RunId != run.Id))
        {
            throw new ArgumentException($"The transcript must be run {run.Id}'s.", nameof(transcript));
        }
    }

    // The registered models that match the provenance's model; the prompt version is compared on the run.
    private static List<Id<ModelRegistration>> CurrentModels(List<ModelRegistration> models, AnalyzerProvenance provenance) =>
        [.. models.Where(model => provenance.Matches(model, provenance.PromptVersion)).Select(model => model.Id)];

    // Active runs of the analyzer from another model, or with another prompt version.
    private static async Task<IReadOnlyList<Id<MediaItem>>> OutdatedRunsAsync(
        LibraryDbContext db,
        AnalyzerProvenance provenance,
        List<ModelRegistration> models,
        CancellationToken cancellationToken)
    {
        var currentModels = CurrentModels(models, provenance);
        var analyzer = provenance.Analyzer;
        var promptVersion = provenance.PromptVersion;
        return await db.AnalysisRuns.AsNoTracking()
            .Where(run => run.Analyzer == analyzer && run.IsActive)
            .Where(run => !currentModels.Contains(run.ModelId) || run.PromptVersion != promptVersion)
            .Where(run => db.MediaItems.Any(item => item.Id == run.ItemId && item.Status != MediaItemStatus.Missing))
            .Where(run => !db.ItemPairs.Any(pair => pair.ItemId == run.ItemId))
            .Select(run => run.ItemId)
            .Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    // Indexed videos without an active or staged transcript run, unless transcribing them failed for good or doesn't apply.
    private static async Task<IReadOnlyList<Id<MediaItem>>> UntranscribedVideosAsync(LibraryDbContext db, CancellationToken cancellationToken) =>
        await db.MediaItems.AsNoTracking()
            .Where(item => item.MediaType == MediaType.Video && item.Status == MediaItemStatus.Indexed)
            .Where(item => !db.AnalysisRuns.Any(run => run.ItemId == item.Id && run.Analyzer == AnalyzerKeys.Transcript && (run.IsActive || run.IsStaged)))
            .Where(item => !db.AnalyzerStates.Any(state => state.ItemId == item.Id
                && state.Analyzer == AnalyzerKeys.Transcript
                && ((state.Status == AnalyzerStatus.Failed && !state.IsRetryable) || state.Status == AnalyzerStatus.NotApplicable)))
            .Select(item => item.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    // Items with vectors, none of them from a current model.
    private static async Task<IReadOnlyList<Id<MediaItem>>> OutdatedEmbeddingsAsync(
        LibraryDbContext db,
        List<Id<ModelRegistration>> currentModels,
        CancellationToken cancellationToken) =>
        await db.Embeddings.AsNoTracking()
            .Where(embedding => !currentModels.Contains(embedding.ModelId))
            .Select(embedding => embedding.ItemId)
            .Distinct()
            .Where(itemId => !db.Embeddings.Any(embedding => embedding.ItemId == itemId && currentModels.Contains(embedding.ModelId)))
            .Where(itemId => db.MediaItems.Any(item => item.Id == itemId && item.Status != MediaItemStatus.Missing))
            .Where(itemId => !db.ItemPairs.Any(pair => pair.ItemId == itemId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    // E08-S01-T03 (D021): a run that changed the effective values puts a reviewed item back in the review queue. It's
    // the same transaction as the run, and only the review columns are written, so a favourite or file change made
    // meanwhile is kept. The change time is the later of the run's completion and now, so it is never older than a review
    // made while the run was applied (D076: the newer change wins). An item that is already unreviewed keeps its time
    // (D079), like MediaItem.MarkUnreviewed.
    private static Task ReturnToReviewAsync(LibraryDbContext db, AnalysisRun run, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var completedAt = run.CompletedAt ?? throw new InvalidOperationException($"Run {run.Id} isn't completed.");
        var changedAt = completedAt > now ? completedAt : now;
        return db.MediaItems
            .Where(item => item.Id == run.ItemId && item.ReviewStatus == ReviewStatus.Reviewed)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(item => item.ReviewStatus, ReviewStatus.Unreviewed)
                    .SetProperty(item => item.ReviewOutcome, (ReviewOutcome?)null)
                    .SetProperty(item => item.ReviewStatusChangedAt, changedAt),
                cancellationToken);
    }

    private static async Task EnsureItemAsync(LibraryDbContext db, Id<MediaItem> itemId, CancellationToken cancellationToken)
    {
        if (!await db.MediaItems.AnyAsync(item => item.Id == itemId, cancellationToken).ConfigureAwait(false))
        {
            throw new KeyNotFoundException($"Media item {itemId} doesn't exist.");
        }
    }

    internal static async Task ReplaceAsync(LibraryDbContext db, IReadOnlyCollection<AnalyzerState> states, CancellationToken cancellationToken)
    {
        foreach (var state in states)
        {
            await db.AnalyzerStates.Where(existing => existing.ItemId == state.ItemId && existing.Analyzer == state.Analyzer)
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }

        // The last state of an item and analyzer wins.
        db.AnalyzerStates.AddRange(states.GroupBy(state => (state.ItemId, state.Analyzer)).Select(group => group.Last()));
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        db.ChangeTracker.Clear();
    }
}
