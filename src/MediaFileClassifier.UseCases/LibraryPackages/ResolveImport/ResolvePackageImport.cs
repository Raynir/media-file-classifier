using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediaFileClassifier.UseCases.LibraryPackages.ImportReport;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;

/// <summary>
/// Merges the matches of the last import's report that needed review and that the user confirmed (E07-S09-T04, D930). Each
/// pair is a package item and the library item it merges into. The items merge from the package copy kept in the library
/// (<c>imports/last.mfcpkg</c>), without the package's collections and saved searches, which the import merged already.
/// Items that are merged already are left alone (and counted in <see cref="PackageResolveResult.IgnoredCount"/>), so
/// repeating a choice changes nothing. The copy is opened once, and the pairs are merged in parts of about 200, each one
/// write transaction together with its decisions (MFC-1202). So a cancel, a failure or the library closing keeps the parts
/// merged so far, and the report lists only the others as open. Pairs whose library item is gone are left out, and the others
/// are merged.
/// </summary>
/// <param name="Pairs">The confirmed pairs; a package item may come with several library items.</param>
public sealed record MergePackageMatchesCommand(IReadOnlyList<PackageMergePair> Pairs) : IRequest<PackageResolveResult>
{
    /// <summary>
    /// Gets what is told how many of the package items are merged and stored so far, after each part, or <c>null</c>.
    /// </summary>
    public IProgress<PackageResolveProgress>? Progress { get; init; }
}

/// <summary>
/// How far a merge of confirmed matches is.
/// </summary>
/// <param name="Done">Package items merged and stored.</param>
/// <param name="Total">Package items to merge.</param>
public sealed record PackageResolveProgress(int Done, int Total);

/// <summary>
/// Stores that Needs review items were skipped (they're listed as unmatched then), or that they are to be reviewed again.
/// Nothing in the library changes.
/// </summary>
/// <param name="PackageItemIds">The package items.</param>
/// <param name="Decision">Skip, or None to review again; merging has its own command.</param>
public sealed record DecidePackageMatchesCommand(IReadOnlyCollection<Guid> PackageItemIds, PackageItemDecision Decision) : IRequest<PackageResolveResult>;

/// <summary>
/// Decides conflicts of the last import's report. Taking the package's value changes the library items, as the user's own
/// edit (D935, DNEW-8); keeping the library's value, or deciding again later, only stores the choice. A taken value can't be
/// changed back here: the user edits the item.
/// </summary>
/// <param name="ConflictIds">The conflicts' numbers in the report.</param>
/// <param name="Decision">The choice.</param>
public sealed record ResolvePackageConflictsCommand(IReadOnlyCollection<long> ConflictIds, PackageConflictDecision Decision) : IRequest<PackageResolveResult>;

/// <summary>
/// What resolving did, or why it didn't.
/// </summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="MergedCount">Library items merged into, or taken into, by this call.</param>
/// <param name="GoneItemIds">For <see cref="PackageResolveOutcome.ItemGone"/>: the library items that are gone or removed.</param>
/// <param name="IgnoredCount">Pairs left out because their package item was merged by an earlier call. A package item
/// merges once, so the view offers all its library items in one call.</param>
public sealed record PackageResolveResult(PackageResolveOutcome Outcome, int MergedCount = 0, IReadOnlyList<Id<MediaItem>>? GoneItemIds = null, int IgnoredCount = 0)
{
    /// <summary>
    /// Gets whether the library changed. After <see cref="PackageResolveOutcome.DecisionNotStored"/> it did.
    /// </summary>
    public bool LibraryChanged => MergedCount > 0 || Outcome == PackageResolveOutcome.DecisionNotStored;

    /// <summary>
    /// Gets the package items a merge stored as merged in the report.
    /// </summary>
    public IReadOnlyList<Guid> MergedPackageItemIds { get; init; } = [];
}

/// <summary>
/// How resolving ended. Nothing was changed unless it says so.
/// </summary>
public enum PackageResolveOutcome
{
    /// <summary>
    /// Done and stored.
    /// </summary>
    Done,

    /// <summary>
    /// No library is open, or processing isn't available.
    /// </summary>
    Unavailable,

    /// <summary>
    /// An import is running or waiting; its report will replace this one.
    /// </summary>
    ImportRunning,

    /// <summary>
    /// The library has no import report.
    /// </summary>
    NoReport,

    /// <summary>
    /// The package copy in the library is gone, so the matches can't be merged; the user can import the package again.
    /// </summary>
    PackageCopyMissing,

    /// <summary>
    /// The package copy isn't the one the report is of (another size or export time, or it can't be read).
    /// </summary>
    PackageCopyChanged,

    /// <summary>
    /// A library item of a pair or conflict is gone, or was removed since the matching; see
    /// <see cref="PackageResolveResult.GoneItemIds"/>. The view refreshes. Of merges, the pairs with a library item still
    /// there were merged and stored (<see cref="PackageResolveResult.MergedCount"/>); of conflicts, nothing was taken.
    /// </summary>
    ItemGone,

    /// <summary>
    /// A pair, item or conflict isn't in the report, or isn't open to this choice.
    /// </summary>
    UnknownChoice,

    /// <summary>
    /// The library took a conflict's value, but the choice couldn't be stored, so the report still shows it as open.
    /// Choosing again is harmless.
    /// </summary>
    DecisionNotStored,

    /// <summary>
    /// The merge was cancelled, or its library closed. What was merged until then is kept and stored
    /// (<see cref="PackageResolveResult.MergedPackageItemIds"/>); the others are still open.
    /// </summary>
    Stopped,

    /// <summary>
    /// The merge failed after a part of it was stored (<see cref="PackageResolveResult.MergedPackageItemIds"/>); the others
    /// are still open. A failure before that is thrown.
    /// </summary>
    Interrupted,
}

/// <summary>
/// Held while matches or conflicts are resolved, so two resolves don't merge the same items twice, and no import starts
/// meanwhile (its backup would miss the merge, and it would replace the report being resolved). The import's command
/// handler refuses with <see cref="ImportPackageOutcome.Busy"/> while it's held.
/// </summary>
internal static class PackageResolveLock
{
    public static SemaphoreSlim Gate { get; } = new(1, 1);
}

/// <summary>
/// Handles <see cref="MergePackageMatchesCommand"/>, <see cref="DecidePackageMatchesCommand"/> and
/// <see cref="ResolvePackageConflictsCommand"/>. Resolving isn't a job, so it can't be cancelled by the job system: a merge
/// registers as work on its library, which closing the library stops.
/// </summary>
/// <param name="support">Builds the merge options and announces the changes.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
/// <param name="jobs">The job system, or <c>null</c> where there's none.</param>
/// <param name="reader">Opens the package copy, or <c>null</c> where packages can't be read.</param>
/// <param name="work">Where a merge registers while it runs, or <c>null</c> where nothing closes the library.</param>
public sealed class ResolvePackageImportHandler(
    PackageMergeSupport support,
    TimeProvider clock,
    ILogger<ResolvePackageImportHandler> logger,
    IJobSystem? jobs = null,
    ILibraryPackageReader? reader = null,
    LibraryWorkRegistry? work = null) :
    IRequestHandler<MergePackageMatchesCommand, PackageResolveResult>,
    IRequestHandler<DecidePackageMatchesCommand, PackageResolveResult>,
    IRequestHandler<ResolvePackageConflictsCommand, PackageResolveResult>
{
    // Small enough that another write or a close waits well under a second; each part costs one commit.
    internal int PartSize { get; init; } = 200;

    /// <inheritdoc />
    public async Task<PackageResolveResult> Handle(MergePackageMatchesCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            return await RunAsync((scheduler, token) => MergeAsync(scheduler, request, token), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new(PackageResolveOutcome.Stopped);
        }
    }

    /// <inheritdoc />
    public Task<PackageResolveResult> Handle(DecidePackageMatchesCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Decision == PackageItemDecision.Merge)
        {
            throw new ArgumentException("Merging has its own command.", nameof(request));
        }

        return RunAsync((scheduler, token) => DecideAsync(scheduler.Library, request, token), cancellationToken);
    }

    /// <inheritdoc />
    public Task<PackageResolveResult> Handle(ResolvePackageConflictsCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return RunAsync((scheduler, token) => ResolveConflictsAsync(scheduler.Library, request, token), cancellationToken);
    }

    private async Task<PackageResolveResult> RunAsync(Func<IJobScheduler, CancellationToken, Task<PackageResolveResult>> resolve, CancellationToken cancellationToken)
    {
        await PackageResolveLock.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Read under the lock: an undo holds it while it closes and opens the library.
            if (jobs?.Current is not { } scheduler || reader is null)
            {
                return new(PackageResolveOutcome.Unavailable);
            }

            var unfinished = await scheduler.Library.Jobs.GetUnfinishedJobsAsync(cancellationToken).ConfigureAwait(false);
            return unfinished.Any(job => job.Type == PackageImportJobs.Job)
                ? new(PackageResolveOutcome.ImportRunning)
                : await resolve(scheduler, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            PackageResolveLock.Gate.Release();
        }
    }

    private async Task<PackageResolveResult> DecideAsync(IOpenLibrary library, DecidePackageMatchesCommand request, CancellationToken cancellationToken)
    {
        if (await library.ImportReport.GetAsync(cancellationToken).ConfigureAwait(false) is null)
        {
            return new(PackageResolveOutcome.NoReport);
        }

        var ids = request.PackageItemIds.Distinct().ToList();
        var entries = await library.ImportReport.GetItemsAsync(ids, cancellationToken).ConfigureAwait(false);
        if (entries.Count != ids.Count || entries.Any(entry => entry.Item.Outcome != PackageMatchOutcome.NeedsReview || entry.Item.Decision == PackageItemDecision.Merge))
        {
            return new(PackageResolveOutcome.UnknownChoice);
        }

        await library.ImportReport.DecideItemsAsync(ids, request.Decision, clock.GetUtcNow(), null, cancellationToken).ConfigureAwait(false);
        return new(PackageResolveOutcome.Done);
    }

    private async Task<PackageResolveResult> MergeAsync(IJobScheduler scheduler, MergePackageMatchesCommand request, CancellationToken cancellationToken)
    {
        using var running = work?.Begin(scheduler.Library, LibraryWorkKind.ImportMerge, cancellationToken);
        var token = running?.Token ?? cancellationToken;
        try
        {
            return await MergeRegisteredAsync(scheduler, request, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Nothing was merged yet.
            return new(PackageResolveOutcome.Stopped);
        }
    }

    private async Task<PackageResolveResult> MergeRegisteredAsync(IJobScheduler scheduler, MergePackageMatchesCommand request, CancellationToken cancellationToken)
    {
        var library = scheduler.Library;
        var overview = await library.ImportReport.GetAsync(cancellationToken).ConfigureAwait(false);
        if (overview is null)
        {
            return new(PackageResolveOutcome.NoReport);
        }

        var packageIds = request.Pairs.Select(pair => pair.PackageItemId).Distinct().ToList();
        var entries = (await library.ImportReport.GetItemsAsync(packageIds, cancellationToken).ConfigureAwait(false)).ToDictionary(entry => entry.Item.PackageItemId);
        var pairs = new List<PackageMergePair>();
        var ignored = 0;
        foreach (var pair in request.Pairs.Distinct())
        {
            if (!entries.TryGetValue(pair.PackageItemId, out var entry)
                || entry.Item.Outcome != PackageMatchOutcome.NeedsReview
                || entry.Matches.All(match => match.ItemId != pair.TargetItemId))
            {
                return new(PackageResolveOutcome.UnknownChoice);
            }

            // Merged already, which a repeated click or a second window can cause: its data is in the library.
            if (entry.Item.Decision != PackageItemDecision.Merge)
            {
                pairs.Add(pair);
            }
            else
            {
                ignored++;
            }
        }

        if (pairs.Count == 0)
        {
            return new(PackageResolveOutcome.Done, IgnoredCount: ignored);
        }

        var copy = library.Layout.ImportedPackagePath;
        if (!File.Exists(copy))
        {
            return new(PackageResolveOutcome.PackageCopyMissing);
        }

        if (new FileInfo(copy).Length != overview.Import.PackageSize)
        {
            return new(PackageResolveOutcome.PackageCopyChanged);
        }

        // A removed file takes no merge, and doesn't hold back the others. A package item none of whose files is left
        // stays open.
        var gone = await FindGoneAsync(library, pairs.Select(pair => pair.TargetItemId), cancellationToken).ConfigureAwait(false);
        pairs.RemoveAll(pair => gone.Contains(pair.TargetItemId));
        var goneIds = gone.Count > 0 ? gone : null;
        var outcome = gone.Count > 0 ? PackageResolveOutcome.ItemGone : PackageResolveOutcome.Done;
        if (pairs.Count == 0)
        {
            return new(outcome, GoneItemIds: goneIds, IgnoredCount: ignored);
        }

        var opened = await reader!.OpenAsync(copy, cancellationToken).ConfigureAwait(false);
        if (opened.Package is not { } package)
        {
            logger.LogWarning("The package copy of the import report can't be read: {Problem}", opened.Refusal);
            return new(PackageResolveOutcome.PackageCopyChanged);
        }

        await using (package.ConfigureAwait(false))
        {
            // After a restore, the copy can be of a later import, and merging its values can't be undone.
            if (!overview.Import.IsOfPackageFrom(package.Manifest.CreatedAt))
            {
                logger.LogWarning("The package copy isn't the one the import report is of");
                return new(PackageResolveOutcome.PackageCopyChanged);
            }

            var setup = await support.CreateOptionsAsync(library, includeLibraryData: false, null, null, cancellationToken).ConfigureAwait(false);

            // A file that got its picture since the import is hidden behind it now (MFC-675). The report has the file.
            var mains = await library.Pairs.GetMainItemsAsync([.. pairs.Select(pair => pair.TargetItemId)], cancellationToken).ConfigureAwait(false);
            var ofHidden = await PairedPackageItems.FindOfHiddenAsync(library, pairs, id => entries[id].Item.RelativePath, cancellationToken).ConfigureAwait(false);
            var targets = PairedPackageItems.Order(
                [
                    .. pairs.Select(pair => mains.TryGetValue(pair.TargetItemId, out var main)
                        ? pair with { TargetItemId = main, IsOfHiddenFile = true }
                        : pair with { IsOfHiddenFile = ofHidden.Contains(pair) }).Distinct(),
                ],
                pair => pair.IsOfHiddenFile);

            // The report's row has the file that was matched.
            var matched = pairs.Where(pair => mains.ContainsKey(pair.TargetItemId))
                .GroupBy(pair => (pair.PackageItemId, mains[pair.TargetItemId]), pair => pair.TargetItemId)
                .ToDictionary(group => group.Key, group => group.ToList());
            var options = setup.Options with
            {
                Decision = new(clock.GetUtcNow(), merge => merge with
                {
                    Changes = [.. merge.Changes.SelectMany(change => matched.GetValueOrDefault((change.PackageItemId, change.TargetItemId), []).Select(id => change with { TargetItemId = id }).Prepend(change))],
                }),
            };
            var (merges, stop) = await MergePartsAsync(library, package.ReadPath, targets, matched, FromPackage(overview.Import), options, request.Progress, cancellationToken).ConfigureAwait(false);

            // The parts are saved. However the merge ended, the views and the embedding queue must hear of them.
            var merge = Combine(merges);
            await support.AnnounceAsync(merge, scheduler).ConfigureAwait(false);

            // A file removed while the parts before it were merged took no merge, and its package item is still open.
            var isComplete = merge.MergedPackageItemIds.Count == targets.Select(pair => pair.PackageItemId).Distinct().Count();
            return new(stop ?? (isComplete ? outcome : PackageResolveOutcome.ItemGone), merge.MergedCount, goneIds, ignored) { MergedPackageItemIds = merge.MergedPackageItemIds };
        }
    }

    // The package's file name stands for the library's name, which the export suggests for it.
    private static MetadataOperation FromPackage(PackageImport import) => new(MetadataOperationKind.Import)
    {
        Detail = new MetadataOperationDetail { Name = Path.GetFileNameWithoutExtension(import.PackageName) },
    };

    // Merges part by part, until all are merged or something stops it.
    private async Task<(IReadOnlyList<PackageMergeResult> Merges, PackageResolveOutcome? Stop)> MergePartsAsync(
        IOpenLibrary library,
        string packagePath,
        IReadOnlyList<PackageMergePair> pairs,
        Dictionary<(Guid PackageItemId, Id<MediaItem> PictureId), List<Id<MediaItem>>> matched,
        MetadataOperation operation,
        PackageMergeOptions options,
        IProgress<PackageResolveProgress>? progress,
        CancellationToken cancellationToken)
    {
        var merges = new List<PackageMergeResult>();
        var total = pairs.Select(pair => pair.PackageItemId).Distinct().Count();
        var done = 0;
        progress?.Report(new(done, total));
        foreach (var part in PackageMergeParts.Split(pairs, PartSize))
        {
            try
            {
                // Other writes ran since the last part, so a file can have got its picture meanwhile.
                var current = merges.Count == 0 ? part : await RedirectAsync(library, part, matched, cancellationToken).ConfigureAwait(false);
                merges.Add(await library.PackageMerger.MergeAsync(packagePath, current, operation, options, null, cancellationToken).ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return (merges, PackageResolveOutcome.Stopped);
            }
            catch (ObjectDisposedException) when (merges.Count > 0)
            {
                // The library closed without stopping this first.
                return (merges, PackageResolveOutcome.Stopped);
            }
#pragma warning disable CA1031
            catch (Exception exception) when (merges.Count > 0 && exception is not OutOfMemoryException)
#pragma warning restore CA1031
            {
                logger.LogError(exception, "Merging the confirmed matches failed after {Done} of {Total}", done, total);
                return (merges, PackageResolveOutcome.Interrupted);
            }

            done += part.Select(pair => pair.PackageItemId).Distinct().Count();
            progress?.Report(new(done, total));
        }

        return (merges, null);
    }

    // Sends what a part has for files that are hidden behind a picture by now to the picture, as before the first part.
    private static async Task<IReadOnlyList<PackageMergePair>> RedirectAsync(
        IOpenLibrary library,
        IReadOnlyList<PackageMergePair> part,
        Dictionary<(Guid PackageItemId, Id<MediaItem> PictureId), List<Id<MediaItem>>> matched,
        CancellationToken cancellationToken)
    {
        var mains = await library.Pairs.GetMainItemsAsync([.. part.Select(pair => pair.TargetItemId)], cancellationToken).ConfigureAwait(false);
        if (mains.Count == 0)
        {
            return part;
        }

        foreach (var pair in part)
        {
            if (mains.TryGetValue(pair.TargetItemId, out var main))
            {
                if (!matched.TryGetValue((pair.PackageItemId, main), out var files))
                {
                    matched[(pair.PackageItemId, main)] = files = [];
                }

                files.Add(pair.TargetItemId);
            }
        }

        return PairedPackageItems.Order(
            [.. part.Select(pair => mains.TryGetValue(pair.TargetItemId, out var main) ? pair with { TargetItemId = main, IsOfHiddenFile = true } : pair)],
            pair => pair.IsOfHiddenFile);
    }

    // What the parts did together, as far as announcing it needs.
    private static PackageMergeResult Combine(IReadOnlyList<PackageMergeResult> merges) =>
        new(
            merges.Sum(merge => merge.MergedCount),
            [.. merges.SelectMany(merge => merge.Changes)],
            [.. merges.SelectMany(merge => merge.Conflicts)],
            merges.Sum(merge => merge.SkippedRows))
        {
            LibraryData = new()
            {
                CustomFieldsAdded = merges.Sum(merge => merge.LibraryData.CustomFieldsAdded),
                CustomFieldChoicesAdded = merges.Sum(merge => merge.LibraryData.CustomFieldChoicesAdded),
            },
            ItemsToEmbed = [.. merges.SelectMany(merge => merge.ItemsToEmbed).Distinct()],
            MergedPackageItemIds = [.. merges.SelectMany(merge => merge.MergedPackageItemIds)],
        };

    private async Task<PackageResolveResult> ResolveConflictsAsync(IOpenLibrary library, ResolvePackageConflictsCommand request, CancellationToken cancellationToken)
    {
        if (await library.ImportReport.GetAsync(cancellationToken).ConfigureAwait(false) is not { } report)
        {
            return new(PackageResolveOutcome.NoReport);
        }

        var ids = request.ConflictIds.Distinct().ToList();
        var wanted = ids.ToHashSet();
        var conflicts = (await library.ImportReport.GetConflictsAsync(cancellationToken).ConfigureAwait(false))
            .Where(conflict => wanted.Contains(conflict.Id))
            .ToList();
        if (conflicts.Count != ids.Count)
        {
            return new(PackageResolveOutcome.UnknownChoice);
        }

        IReadOnlyList<Id<MediaItem>> changed = [];
        if (request.Decision == PackageConflictDecision.TakeIncoming)
        {
            // A value taken already is in the library; taking it again would overwrite the user's edits since.
            var open = conflicts.Where(conflict => conflict.Decision != PackageConflictDecision.TakeIncoming).ToList();
            var gone = await FindGoneAsync(library, open.Select(conflict => conflict.ItemId).Distinct(), cancellationToken).ConfigureAwait(false);
            if (gone.Count > 0)
            {
                return new(PackageResolveOutcome.ItemGone, GoneItemIds: gone);
            }

            if (open.Exists(conflict => conflict.Kind == PackageConflictKind.CustomField))
            {
                // One whose field or choice is gone or changed since the caller read it stays undecided.
                var fields = (await library.CustomFields.GetAllAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).ToDictionary(field => field.Field.Id);
                var lost = open.Where(conflict => conflict.Kind == PackageConflictKind.CustomField
                        && !GetImportConflictsQueryHandler.CanTake(
                            conflict.CustomFieldId is { } id ? fields.GetValueOrDefault(id) : null,
                            CustomFieldValue.FromLogValue(conflict.Incoming)))
                    .Select(conflict => conflict.Id).ToHashSet();
                open.RemoveAll(conflict => lost.Contains(conflict.Id));
                ids.RemoveAll(lost.Contains);
            }

            if (open.Count > 0)
            {
                // A value for a file that got its picture since goes to the picture (MFC-675); its review state is its own.
                var mains = await library.Pairs.GetMainItemsAsync([.. open.Select(conflict => conflict.ItemId)], cancellationToken).ConfigureAwait(false);
                changed = await library.PackageMerger.TakeIncomingAsync(
                    [
                        .. open.Select(conflict => conflict.ToMergeConflict()).Select(conflict =>
                            conflict.Kind != PackageConflictKind.ReviewStatus && mains.TryGetValue(conflict.TargetItemId, out var main) ? conflict with { TargetItemId = main } : conflict),
                    ],
                    FromPackage(report.Import),
                    cancellationToken).ConfigureAwait(false);
            }
        }

        try
        {
            await library.ImportReport.DecideConflictsAsync(ids, request.Decision, clock.GetUtcNow(), CancellationToken.None).ConfigureAwait(false);
            return new(PackageResolveOutcome.Done, changed.Count);
        }
#pragma warning disable CA1031
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            logger.LogError(exception, "Took the package's values for {Count} items, but couldn't store the choice", changed.Count);
            return new(PackageResolveOutcome.DecisionNotStored, changed.Count);
        }
        finally
        {
            await support.AnnounceChangedAsync(changed).ConfigureAwait(false);
        }
    }

    // A library item that is gone, or was removed from the library.
    private static async Task<IReadOnlyList<Id<MediaItem>>> FindGoneAsync(IOpenLibrary library, IEnumerable<Id<MediaItem>> itemIds, CancellationToken cancellationToken)
    {
        var wanted = itemIds.Distinct().ToList();
        var present = (await library.Items.GetByIdsAsync(wanted, cancellationToken).ConfigureAwait(false))
            .Where(item => item.Status != MediaItemStatus.Excluded)
            .Select(item => item.Id)
            .ToHashSet();
        return [.. wanted.Where(id => !present.Contains(id))];
    }
}
