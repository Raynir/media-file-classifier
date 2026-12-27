using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Transcripts;

namespace MediaFileClassifier.Infrastructure.Abstractions.Repositories;

/// <summary>
/// Stores how each analyzer last ended for each item (E06-S01-T03), and applies an analyzer's run together with its
/// state.
/// </summary>
public interface IAnalyzerStateRepository
{
    /// <summary>
    /// Raised after a run was applied (<see cref="ApplyRunAsync"/>) or staged (<see cref="StageRunAsync"/>): the item's AI
    /// results, and with them its place in the review queue or the New suggestions queue, may have changed (E08-S01-T04,
    /// E08-S06-T04). It's raised on the writing thread. The default does nothing.
    /// </summary>
    event EventHandler? Changed
    {
        add { }
        remove { }
    }

    /// <summary>
    /// Gets an item's analyzer states.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>One state per analyzer that has run, in no particular order.</returns>
    Task<IReadOnlyList<AnalyzerState>> GetForItemAsync(Id<MediaItem> itemId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes analyzer states, replacing each item's earlier state of the same analyzer, in one write.
    /// </summary>
    /// <param name="states">The states.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the states are stored.</returns>
    /// <exception cref="KeyNotFoundException">An item doesn't exist.</exception>
    Task SetAsync(IReadOnlyCollection<AnalyzerState> states, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the items whose analyzer ended with a status, e.g. every item whose OCR failed, for a retry.
    /// </summary>
    /// <param name="analyzer">Analyzer key.</param>
    /// <param name="status">The status.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items' IDs.</returns>
    Task<IReadOnlyList<Id<MediaItem>>> GetItemsAsync(string analyzer, AnalyzerStatus status, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds the items whose results came from another provider, model or prompt version than the current one
    /// (E06-S07-T01): the describer and OCR by their active run, the embedding by its vectors (an item with vectors,
    /// none of them from the current model). Items without results of an analyzer, and missing items, are never outdated.
    /// </summary>
    /// <param name="current">What each analyzer uses now; analyzers left out are never outdated.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The outdated items per analyzer.</returns>
    Task<OutdatedAnalysis> GetOutdatedAsync(IReadOnlyCollection<AnalyzerProvenance> current, CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies an analyzer's completed run to the item's metadata (<see cref="ItemMetadata.ApplyRun"/>) and writes the
    /// analyzer's state, in one write, so the result and its state are stored together or not at all. When the run
    /// changes the item's effective values, a reviewed item goes back to Unreviewed in the same write (D021,
    /// E08-S01-T03), with the later of the run's completion and now as the change time.
    /// </summary>
    /// <param name="run">The completed run.</param>
    /// <param name="values">Field values the run produced.</param>
    /// <param name="tags">AI tag assignments the run produced.</param>
    /// <param name="retainedPreviousRuns">How many previous runs of the analyzer to keep.</param>
    /// <param name="state">The analyzer's new state.</param>
    /// <param name="jobId">The job that analyzed the item, for the edit history; <see langword="null"/> if none did.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The pruned runs, and whether the effective values changed.</returns>
    /// <exception cref="KeyNotFoundException">The item doesn't exist.</exception>
    Task<RunApplication> ApplyRunAsync(
        AnalysisRun run,
        IReadOnlyCollection<AiFieldValue> values,
        IReadOnlyCollection<TagAssignment> tags,
        int retainedPreviousRuns,
        AnalyzerState state,
        Id<ProcessingJob>? jobId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores an analyzer's completed run as staged for review (<see cref="ItemMetadata.StageRun"/>, E08-S06-T03) and
    /// writes the analyzer's state, in one write. The item's effective values and review state don't change; an older
    /// staged run of the analyzer is replaced.
    /// </summary>
    /// <param name="run">The completed run.</param>
    /// <param name="values">Field values the run produced.</param>
    /// <param name="tags">AI tag assignments the run produced.</param>
    /// <param name="state">The analyzer's new state.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The replaced staged run, if any.</returns>
    /// <exception cref="KeyNotFoundException">The item doesn't exist.</exception>
    Task<RunApplication> StageRunAsync(
        AnalysisRun run,
        IReadOnlyCollection<AiFieldValue> values,
        IReadOnlyCollection<TagAssignment> tags,
        AnalyzerState state,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores a transcription run (E06-S09-T04): applied as <see cref="ApplyRunAsync"/> does, or staged as
    /// <see cref="StageRunAsync"/> does, and in the same write the video's transcript replaces the item's. The
    /// transcript isn't a suggestion, so it's replaced also when the run is staged: the segments always follow the
    /// latest transcription.
    /// </summary>
    /// <param name="run">The completed run.</param>
    /// <param name="values">Field values the run produced: the transcript's text, if any.</param>
    /// <param name="retainedPreviousRuns">How many previous runs of the analyzer to keep, when applied.</param>
    /// <param name="state">The analyzer's new state.</param>
    /// <param name="transcript">The run's transcript.</param>
    /// <param name="staged">Whether the run is staged for review instead of applied.</param>
    /// <param name="jobId">The job that analyzed the item, for the edit history; <see langword="null"/> if none did.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>As <see cref="ApplyRunAsync"/> or <see cref="StageRunAsync"/>.</returns>
    /// <exception cref="KeyNotFoundException">The item doesn't exist.</exception>
    Task<RunApplication> StoreTranscriptRunAsync(
        AnalysisRun run,
        IReadOnlyCollection<AiFieldValue> values,
        int retainedPreviousRuns,
        AnalyzerState state,
        ItemTranscript transcript,
        bool staged,
        Id<ProcessingJob>? jobId,
        CancellationToken cancellationToken = default);
}
