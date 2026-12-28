using System.Diagnostics;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Matching;
using MediaFileClassifier.UseCases.Libraries.CreateLibraryBackup;
using MediaFileClassifier.UseCases.Tags.Operations;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;

/// <summary>
/// Imports one library package (E07-S09-T03): backup, copy of the package, matching, merge, report. AI work is held
/// meanwhile (D933). Until the merge is saved, a cancel or failure leaves the library, the last report and its package
/// copy as they were and deletes the new backup; after that nothing is cancelled any more, so the report isn't lost.
/// </summary>
/// <param name="imports">The requests and progress of this app run's imports.</param>
/// <param name="sender">Sends the backup command.</param>
/// <param name="support">Builds the merge options and announces what a merge changed.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
/// <param name="reader">Opens the package, or <c>null</c> where packages can't be read: the other jobs still run there.</param>
/// <param name="matchers">Matches its items with the library's, or <c>null</c> like the reader.</param>
/// <param name="tagOperations">The library-wide tag changes, which don't run during an import (D1182).</param>
public sealed class ImportPackageStage(
    PackageImports imports,
    ISender sender,
    PackageMergeSupport support,
    TimeProvider clock,
    ILogger<ImportPackageStage> logger,
    ILibraryPackageReader? reader = null,
    IFileMatcherFactory? matchers = null,
    TagOperationQueue? tagOperations = null) : ILimitExemptStage
{
    private const int CopyBufferSize = 1 << 20;

    /// <inheritdoc />
    public string Stage => PackageImportJobs.Stage;

    /// <inheritdoc />
    public ResourcePool Pool => ResourcePool.Io;

    /// <inheritdoc />
    public async Task HandleAsync(WorkItemContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        var library = context.Library;
        if (!Guid.TryParse(context.WorkItem.Payload, out var id) || imports.Find(id) is not { } packagePath)
        {
            // The request lived in an earlier run of the app. The library is either as it was, or merged without a report
            // when the app was killed between the two; importing again is safe in both cases.
            TryDelete(library.Layout.PartialImportedPackagePath);
            throw new PackageImportException(
                "The import was interrupted when the app closed. Import the package again; the backup from before the import is in the library's backups.");
        }

        var run = new Run(packagePath, library, clock.GetUtcNow());
        try
        {
            var result = await ImportAsync(context, run, cancellationToken).ConfigureAwait(false);
            imports.End(id, new PackageImportOutcome(packagePath, result));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && !run.Merged)
        {
            // Cancelled or paused: the request stays, so a resumed import runs again from the start.
            CleanUp(run);
            imports.Report(null);
            logger.LogInformation("The metadata import into {Library} was stopped", library.Library.Name);
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            CleanUp(run);
            var failure = run.Merged ? PackageImportFailure.ReportNotStored : (exception as PackageImportException)?.Failure ?? PackageImportFailure.Failed;
            logger.LogError(exception, "The metadata import into {Library} failed ({Failure})", library.Library.Name, failure);
            imports.End(
                id,
                new PackageImportOutcome(packagePath, null, failure, (exception as PackageImportException)?.Refusal, exception.Message)
                {
                    BackupPath = run.Merged ? run.BackupPath : null,
                    BackupDrive = (exception as PackageImportException)?.BackupDrive,
                });

            // Without the inner exception, so the failure isn't classified as transient and retried.
            throw new PackageImportException($"The import failed: {exception.Message}");
        }
    }

    private static PackageImportException BackupFailed(CreateLibraryBackupFailure? failure, LibraryLayout layout) => failure switch
    {
        CreateLibraryBackupFailure.NoSpace => new PackageImportException("The backup couldn't be made: the drive is full.")
        {
            Failure = PackageImportFailure.BackupNoSpace,
            BackupDrive = Path.GetPathRoot(layout.BackupsDirectory)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
        },
        CreateLibraryBackupFailure.NotWritable => new PackageImportException("The backup couldn't be made: the backups folder isn't writable.")
        {
            Failure = PackageImportFailure.BackupNotWritable,
        },
        _ => new PackageImportException("The backup couldn't be made.") { Failure = PackageImportFailure.BackupFailed },
    };

    private static PackageImportReport CreateReport(
        PackageImport import,
        PackageMatchResult matches,
        IReadOnlyDictionary<Guid, string> folders,
        PackageMergeResult merge)
    {
        var changes = merge.Changes.ToDictionary(change => (change.PackageItemId, change.TargetItemId));
        var items = new List<PackageImportItem>(matches.Items.Count);
        var links = new List<PackageImportMatch>();
        foreach (var match in matches.Items)
        {
            var item = match.Item;
            items.Add(new PackageImportItem
            {
                PackageItemId = item.Id,
                FolderLabel = folders.GetValueOrDefault(item.FolderId, string.Empty),
                RelativePath = item.RelativePath,
                MediaType = item.MediaType,
                SizeBytes = item.SizeBytes,
                FileCreatedAt = item.FileCreatedAt,
                FileModifiedAt = item.FileModifiedAt,
                Outcome = match.Outcome,
                Kind = match.Kind,
                Reason = match.Reason,
                Similarity = match.Similarity,
            });
            for (var rank = 0; rank < match.Candidates.Count; rank++)
            {
                var candidate = match.Candidates[rank];
                var change = changes.GetValueOrDefault((item.Id, candidate.ItemId));
                links.Add(new PackageImportMatch
                {
                    PackageItemId = item.Id,
                    ItemId = candidate.ItemId,
                    Rank = rank,
                    Similarity = candidate.Similarity,
                    Changes = change?.Kinds ?? PackageItemChangeKinds.None,
                    Fields = change?.Fields ?? [],
                    TagsAdded = change?.TagsAdded ?? 0,
                    CollectionsAdded = change?.CollectionsAdded ?? 0,
                });
            }
        }

        return new PackageImportReport(import, items, links, [.. merge.Conflicts.Select(PackageImportConflict.From)]);
    }

    private async Task<PackageImportResult> ImportAsync(WorkItemContext context, Run run, CancellationToken cancellationToken)
    {
        if (reader is null || matchers is null)
        {
            throw new PackageImportException("Packages can't be read here.");
        }

        var started = Stopwatch.GetTimestamp();
        var library = run.Library;
        imports.Report(new PackageImportProgress(PackageImportStage.Backup));

        // A library-wide tag change that is running ends first: the backup would hold half of it, and undoing the import would bring that back.
        using var tags = tagOperations is null ? null : await tagOperations.HoldAsync(cancellationToken).ConfigureAwait(false);
        var backup = await sender.Send(new CreateLibraryBackupCommand { Library = library, LeaveOutUnfinishedJobs = PackageImportJobs.Job }, cancellationToken).ConfigureAwait(false);
        run.BackupPath = backup.Backup?.Path ?? throw BackupFailed(backup.Failure, library.Layout);

        // Until this import ends, a kill leaves the backup; the record lets a later import clean it up.
        new PendingImportBackups(library.Layout, logger).Add(run.BackupPath);

        // Held apart from the user's own pause, which stays as it is on every way out.
        using var hold = context.Scheduler.HoldPool(ResourcePool.Ai);
        imports.Report(new PackageImportProgress(PackageImportStage.Reading));
        var size = await CopyPackageAsync(run.PackagePath, library.Layout, cancellationToken).ConfigureAwait(false);

        PackageMatchResult matches;
        PackageMergeResult merge;
        LibraryPackageSummary summary;
        Dictionary<Guid, string> folders;
        DateTimeOffset packageCreatedAt;
        ModelIdentity? searchModel;
        var opened = await reader.OpenAsync(library.Layout.PartialImportedPackagePath, cancellationToken).ConfigureAwait(false);
        await using (var package = opened.Package
            ?? throw new PackageImportException($"The package can't be read: {opened.Refusal?.Detail}")
            {
                Failure = PackageImportFailure.PackageUnreadable,
                Refusal = opened.Refusal,
            })
        {
            packageCreatedAt = package.Manifest.CreatedAt;
            summary = await package.ReadSummaryAsync(cancellationToken).ConfigureAwait(false);
            folders = (await package.ReadFoldersAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(folder => folder.Id, folder => folder.Label);

            imports.Report(new PackageImportProgress(PackageImportStage.Matching, 0, summary.ItemCount));
            matches = await new PackageItemMatcher(matchers)
                .MatchAsync(library, package, new Progress(imports, PackageImportStage.Matching, summary.ItemCount), cancellationToken)
                .ConfigureAwait(false);
            (matches, var redirected) = await PairedPackageItems.RedirectAsync(library, matches, cancellationToken).ConfigureAwait(false);
            var pairs = PairedPackageItems.Order(
                [
                    .. matches.Items
                        .Where(match => match.Outcome == PackageMatchOutcome.Matched)
                        .SelectMany(match => match.Candidates.Select(candidate => new PackageMergePair(match.Item.Id, candidate.ItemId))),
                ],
                pair => redirected.Contains((pair.PackageItemId, pair.TargetItemId)));

            var setup = await support.CreateOptionsAsync(
                library,
                includeLibraryData: true,
                (filters, collections) => PackageFilterMapper.Map(filters, matches.Folders, collections),
                () => context.BeginFinalStep(cancellationToken),
                cancellationToken).ConfigureAwait(false);
            var options = setup.Options;
            searchModel = setup.SearchModel;
            imports.Report(new PackageImportProgress(PackageImportStage.Merging, 0, pairs.Count));
            merge = await library.PackageMerger
                .MergeAsync(
                    package.ReadPath,
                    pairs,
                    new MetadataOperation(MetadataOperationKind.Import) { JobId = context.WorkItem.JobId, Detail = new MetadataOperationDetail { Name = summary.LibraryName } },
                    options,
                    new Progress(imports, PackageImportStage.Merging, pairs.Count),
                    cancellationToken)
                .ConfigureAwait(false);
            run.Merged = true;
        }

        // The merge is saved: from here nothing is cancelled.
        imports.Report(new PackageImportProgress(PackageImportStage.Finishing));
        try
        {
            KeepPackageCopy(library.Layout);
            var import = new PackageImport
            {
                Id = Guid.CreateVersion7(),
                PackageName = Path.GetFileName(run.PackagePath),
                PackageSize = size,
                PackageCreatedAt = packageCreatedAt,
                StartedAt = run.StartedAt,
                FinishedAt = clock.GetUtcNow(),
                BackupFileName = Path.GetFileName(run.BackupPath),
                Summary = new PackageImportSummary
                {
                    SkippedRows = merge.SkippedRows,
                    LibraryData = merge.LibraryData,
                    EmbeddedCount = merge.EmbeddedCount,
                    PackageEmbeddingCount = summary.EmbeddingCount,
                    UnavailableModels = merge.UnavailableModels,
                    QueuedToEmbed = merge.ItemsToEmbed.Count,
                    SearchModel = searchModel?.ModelName,
                    ImportedModels = merge.EmbeddedCount == 0
                        ? []
                        : [.. summary.EmbeddingModels.Select(model => model.ModelName).Distinct().Where(name => !merge.UnavailableModels.Contains(name))],
                    Collections = await CollectionFingerprints.ReadAsync(library.Collections, CancellationToken.None).ConfigureAwait(false),
                    CustomFields = await CustomFieldFingerprints.ReadAsync(library.CustomFields, CancellationToken.None).ConfigureAwait(false),
                },
            };
            var previousBackup = (await library.ImportReport.GetAsync(CancellationToken.None).ConfigureAwait(false))?.Import.BackupFileName;
            await library.ImportReport.ReplaceAsync(CreateReport(import, matches, folders, merge), CancellationToken.None).ConfigureAwait(false);

            // At most one import backup is kept (D931): the previous one goes on the record, which also keeps it for the
            // next import if it can't be deleted now.
            var pending = new PendingImportBackups(library.Layout, logger);
            if (previousBackup is not null && Path.GetFileName(previousBackup) == previousBackup)
            {
                pending.Add(Path.Combine(library.Layout.BackupsDirectory, previousBackup));
            }

            pending.DeleteAllExcept(import.BackupFileName);
            logger.LogInformation(
                "Imported a package into {Library} in {ElapsedMs} ms: {Matched} matched, {NeedsReview} to review, {Unmatched} unmatched, {Conflicts} conflicts",
                library.Library.Name,
                (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                matches.MatchedCount,
                matches.NeedsReviewCount,
                matches.UnmatchedCount,
                merge.Conflicts.Count);
            return new PackageImportResult(import.Id, matches.MatchedCount, matches.NeedsReviewCount, matches.UnmatchedCount, merge.Conflicts.Count);
        }
        catch
        {
            // The previous report stays: this import's copy must not pass for its package.
            TryDelete(library.Layout.ImportedPackagePath);
            throw;
        }
        finally
        {
            // Also when the report couldn't be stored: the library did change.
            await support.AnnounceAsync(merge, context.Scheduler).ConfigureAwait(false);
        }
    }

    // The user's file stays as it is; matching and merging read this copy, so it can't change under them.
    private static async Task<long> CopyPackageAsync(string packagePath, LibraryLayout layout, CancellationToken cancellationToken)
    {
        FileStream source;
        try
        {
            source = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new PackageImportException($"The package can't be read: {exception.Message}", exception) { Failure = PackageImportFailure.PackageUnreadable };
        }

        await using (source.ConfigureAwait(false))
        {
            Directory.CreateDirectory(layout.ImportsDirectory);
            var target = new FileStream(layout.PartialImportedPackagePath, FileMode.Create, FileAccess.Write, FileShare.None, CopyBufferSize, FileOptions.Asynchronous);
            await using (target.ConfigureAwait(false))
            {
                await source.CopyToAsync(target, CopyBufferSize, cancellationToken).ConfigureAwait(false);
                return target.Length;
            }
        }
    }

    // Without the copy the report still stands; only its "Needs review" matches can't be merged later.
    private void KeepPackageCopy(LibraryLayout layout)
    {
        try
        {
            File.Move(layout.PartialImportedPackagePath, layout.ImportedPackagePath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogError(exception, "Couldn't keep the package copy in {Directory}", layout.ImportsDirectory);
            TryDelete(layout.PartialImportedPackagePath);

            // An older import's copy must not pass for this one's.
            TryDelete(layout.ImportedPackagePath);
        }
    }

    private void CleanUp(Run run)
    {
        TryDelete(run.Library.Layout.PartialImportedPackagePath);
        if (!run.Merged && run.BackupPath is { } backup && TryDelete(backup))
        {
            // A backup that couldn't be deleted stays on the record for the next successful import.
            new PendingImportBackups(run.Library.Layout, logger).Remove(backup);
        }
    }

    // True when the file is gone.
    private bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Couldn't delete {Path}", path);
            return false;
        }
    }

    // One import: what it has made so far, for the way out.
    private sealed class Run(string packagePath, IOpenLibrary library, DateTimeOffset startedAt)
    {
        public string PackagePath { get; } = packagePath;

        public IOpenLibrary Library { get; } = library;

        public DateTimeOffset StartedAt { get; } = startedAt;

        public string? BackupPath { get; set; }

        public bool Merged { get; set; }
    }

    // Reports on the worker's thread, without a synchronisation context.
    private sealed class Progress(PackageImports imports, PackageImportStage stage, int total) : IProgress<int>
    {
        public void Report(int value) => imports.Report(new PackageImportProgress(stage, value, total));
    }
}

/// <summary>
/// A package import that failed for good.
/// </summary>
public sealed class PackageImportException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PackageImportException"/> class.
    /// </summary>
    public PackageImportException()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PackageImportException"/> class.
    /// </summary>
    /// <param name="message">What failed.</param>
    public PackageImportException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PackageImportException"/> class.
    /// </summary>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The cause.</param>
    public PackageImportException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>
    /// Gets why the import failed.
    /// </summary>
    public PackageImportFailure Failure { get; init; } = PackageImportFailure.Failed;

    /// <summary>
    /// Gets why the reader refused the package, when it did.
    /// </summary>
    public LibraryPackageProblem? Refusal { get; init; }

    /// <summary>
    /// Gets the drive that was too full for the backup.
    /// </summary>
    public string? BackupDrive { get; init; }
}
