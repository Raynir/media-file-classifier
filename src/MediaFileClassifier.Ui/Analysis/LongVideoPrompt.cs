namespace MediaFileClassifier.Ui.Analysis;

/// <summary>
/// The question before an analysis that includes long videos (MFC-1246, D1386), in words.
/// </summary>
/// <param name="Message">What is about to be analyzed, with the time it takes.</param>
/// <param name="ReducedMessage">The same with the fewer frames of the tick.</param>
/// <param name="Warning">How many long videos there are and the frames they may need.</param>
/// <param name="Videos">Their names and durations, longest first.</param>
/// <param name="ReduceLabel">The label of the tick that takes at most 16 frames of them.</param>
/// <param name="Stageable">Whether the results may be staged for review.</param>
public sealed record LongVideoPrompt(
    string Message, string ReducedMessage, string Warning, IReadOnlyList<string> Videos, string ReduceLabel, bool Stageable);

/// <summary>
/// The answer to the question about long videos.
/// </summary>
/// <param name="Confirmed">Whether to analyze.</param>
/// <param name="Staged">Whether to stage the results for review.</param>
/// <param name="Reduce">Whether to take at most 16 frames of the long videos this time.</param>
public sealed record LongVideoAnswer(bool Confirmed, bool Staged = false, bool Reduce = false);
