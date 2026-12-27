using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.UseCases.Review.ResolveSuggestions;

/// <summary>
/// A bulk action of the New suggestions queue (E08-S06-T04, DNEW-B6).
/// </summary>
public enum SuggestionBulkAction
{
    /// <summary>
    /// Accept all new suggestions…: flagged fields take the new value, tag suggestions are accepted.
    /// </summary>
    AcceptAll,

    /// <summary>
    /// Dismiss all…: the current values stay and the suggestions go.
    /// </summary>
    DismissAll,

    /// <summary>
    /// Approve all…: every staged run is applied as a normal re-analysis (DNEW-B3).
    /// </summary>
    ApproveStaged,

    /// <summary>
    /// Discard all…: every staged run is dropped; the items stay as they are.
    /// </summary>
    DiscardStaged,
}

/// <summary>
/// Applies a bulk action of the New suggestions queue to items (E08-S06-T04) through <see cref="EditMetadataCommand"/>,
/// so each item is written in one transaction and the views hear about it. Approving staged runs is a normal activation
/// (DNEW-B3): a reviewed item whose effective values changed goes back to review (D021), as after any re-analysis.
/// </summary>
/// <param name="ItemIds">The items; those without anything to resolve are left alone.</param>
/// <param name="Action">The action.</param>
/// <param name="Progress">Receives the number of items handled so far.</param>
public sealed record ResolveSuggestionsCommand(
    IReadOnlyCollection<Id<MediaItem>> ItemIds,
    SuggestionBulkAction Action,
    IProgress<int>? Progress = null)
    : IRequest<EditMetadataResult>;

/// <summary>
/// Handles <see cref="ResolveSuggestionsCommand"/> for the open library.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="sender">Sends the metadata edit.</param>
/// <param name="clock">The clock, for the review change time.</param>
/// <param name="logger">Logs items that couldn't go back to review after a stopped approval, or <see langword="null"/>.</param>
/// <param name="work">Told about the action, which stops when the library closes, or <see langword="null"/>.</param>
public sealed partial class ResolveSuggestionsCommandHandler(
    ILibrarySession session,
    ISender sender,
    TimeProvider clock,
    ILogger<ResolveSuggestionsCommandHandler>? logger = null,
    LibraryWorkRegistry? work = null)
    : IRequestHandler<ResolveSuggestionsCommand, EditMetadataResult>
{
    /// <inheritdoc />
    public async Task<EditMetadataResult> Handle(ResolveSuggestionsCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library || request.ItemIds.Count == 0)
        {
            return new EditMetadataResult([]);
        }

        // Held to the end, so a stopped approval still puts its items back to review before the library closes.
        using var running = work?.Begin(library, LibraryWorkKind.BulkAction, cancellationToken);
        var token = running?.Token ?? cancellationToken;

        // The callback runs on the writer's thread as each item is applied; a batch that fails rolls back, so only the
        // items really written go back to review.
        var valuesChanged = new HashSet<Id<MediaItem>>();
        MetadataEdit edit = request.Action switch
        {
            SuggestionBulkAction.AcceptAll => new MetadataEdit.AcceptAllSuggestions(),
            SuggestionBulkAction.DismissAll => new MetadataEdit.DismissAllSuggestions(),
            SuggestionBulkAction.ApproveStaged => new MetadataEdit.ApproveStagedRuns(
                library.Library.Settings.RetainedPreviousRuns,
                id =>
                {
                    lock (valuesChanged)
                    {
                        valuesChanged.Add(id);
                    }
                }),
            SuggestionBulkAction.DiscardStaged => new MetadataEdit.DiscardStagedRuns(),
            _ => throw new ArgumentOutOfRangeException(nameof(request), request.Action, "Unknown bulk action."),
        };

        EditMetadataResult result;
        try
        {
            result = await sender.Send(
                new EditMetadataCommand(request.ItemIds, [edit], Progress: request.Progress, Operation: new MetadataOperation(MetadataOperationKind.Review)), token).ConfigureAwait(false);
        }
        catch (Exception) when (Snapshot(valuesChanged, null) is { Count: > 0 } touched)
        {
            // Stopped or failed part-way: the batches written so far stay written. Which ones isn't known here, so every
            // item the approval touched goes back to review; one more review beats a changed item left as reviewed. A failure
            // here is logged, so the caller still sees why the action stopped (e.g. Stop).
            try
            {
                await library.Items.SetReviewAsync(touched, null, clock.GetUtcNow(), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception resetFailure) when (resetFailure is not OutOfMemoryException)
            {
                LogResetFailed(logger ?? (ILogger)NullLogger.Instance, resetFailure, touched.Count);
            }

            throw;
        }

        if (Snapshot(valuesChanged, [.. result.ChangedItemIds.Union(result.HiddenItemIds)]) is { Count: > 0 } reset)
        {
            await library.Items.SetReviewAsync(reset, null, clock.GetUtcNow(), CancellationToken.None).ConfigureAwait(false);
        }

        return result;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't send {Count} items back to review after a bulk approval stopped")]
    private static partial void LogResetFailed(ILogger logger, Exception exception, int count);

    private static List<Id<MediaItem>> Snapshot(HashSet<Id<MediaItem>> changed, IReadOnlyList<Id<MediaItem>>? written)
    {
        lock (changed)
        {
            return written is null ? [.. changed] : [.. written.Where(changed.Contains)];
        }
    }
}
