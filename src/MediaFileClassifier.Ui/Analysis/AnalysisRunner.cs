using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.UseCases.Analysis.AnalyzeScope;
using MediatR;

namespace MediaFileClassifier.Ui.Analysis;

/// <summary>
/// Starts a bulk analysis from the UI (E06-S06-T02): finds the items of a scope, asks before a large run, and queues
/// the job. The count asked about is the count queued, because the job takes the items found here.
/// </summary>
/// <param name="sender">Sends the scope query and command.</param>
/// <param name="dialogs">The confirmation and notices.</param>
/// <param name="localizer">UI strings.</param>
    /// <param name="held">Says when the analysis will run, when a limit holds it.</param>
public sealed class AnalysisRunner(ISender sender, IAnalysisDialogs dialogs, Localizer localizer, HeldAnalysisNotifier? held = null)
{
    private readonly LongVideoQuestion longVideos = new(sender, dialogs, localizer);

    /// <summary>
    /// The number of items from which a run asks first.
    /// </summary>
    public const int ConfirmFrom = 500;

    /// <summary>
    /// Analyzes the items of a scope.
    /// </summary>
    /// <param name="scope">The scope.</param>
    /// <param name="analyzers">Analyzer keys to run, or <see langword="null"/> for the whole profile.</param>
    /// <param name="alreadyConfirmed">Whether the user already agreed, so no question is asked.</param>
    /// <param name="askAlways">Whether to ask however few items there are.</param>
    /// <returns>The result, or <see langword="null"/> when nothing was queued.</returns>
    public async Task<AnalyzeScopeResult?> StartAsync(AnalysisScope scope, IReadOnlyCollection<string>? analyzers = null, bool alreadyConfirmed = false, bool askAlways = false)
    {
        ArgumentNullException.ThrowIfNull(scope);

        var items = await sender.Send(new ResolveAnalysisScopeQuery(scope));
        if (items.Count == 0)
        {
            await dialogs.ShowAsync(localizer.Get("Analyze_NothingToAnalyze"));
            return null;
        }

        // A re-analysis may be staged (DNEW-B5); analysing pending items for the first time has nothing to compare with.
        var stageable = !ReferenceEquals(scope, AnalysisScope.Pending);
        var staged = false;
        var reduce = false;

        // Long videos are asked about whatever the number of items, and also when the user already agreed to the run (D1386).
        if (await longVideos.AskAsync(items, analyzers, stageable && !alreadyConfirmed) is { } answer)
        {
            if (!answer.Confirmed)
            {
                return null;
            }

            (staged, reduce) = (answer.Staged, answer.Reduce);
        }
        else if (!alreadyConfirmed && (askAlways || items.Count >= ConfirmFrom))
        {
            var text = await longVideos.MessageAsync(items.Count, items.Images, items.VideoFrames);
            bool confirmed;
            if (stageable)
            {
                (confirmed, staged) = await dialogs.ConfirmStageableAsync(text, localizer.Get("Analyze_Start"), localizer.Get("Analyze_Cancel"));
            }
            else
            {
                confirmed = await dialogs.ConfirmAsync(text, localizer.Get("Analyze_Start"), localizer.Get("Analyze_Cancel"));
            }

            if (!confirmed)
            {
                return null;
            }
        }

        var description = AnalyzeScopeCommandHandler.Describe(scope, items.Count);
        // The outdated scope is resolved again by the command, so each item runs only its outdated analyzers.
        var target = scope is AnalysisScope.OutdatedScope ? scope : AnalysisScope.Items(items.ItemIds);
        var result = await sender.Send(new AnalyzeScopeCommand(target, analyzers, description, staged)
        {
            ReduceLongVideos = reduce,
        });
        if (result.JobId is null)
        {
            await dialogs.ShowAsync(localizer.Get("Analyze_NotRunning"));
            return null;
        }

        held?.Queued(result.JobId.Value, result.ItemCount);
        return result;
    }
}
