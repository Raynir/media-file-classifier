using System.Diagnostics;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.FlatExport;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.LibraryPackages.ExportPackage;

/// <summary>
/// Writes one library package (E07-S08-T01). Cancelling the job cancels the writer, which leaves the destination as it
/// was. A failure fails the work item without retries: a retry would write the whole package again.
/// </summary>
/// <param name="exports">The requests and progress of this app run's exports.</param>
/// <param name="logger">Logger.</param>
public sealed class ExportPackageStage(PackageExports exports, ILogger<ExportPackageStage> logger) : ILimitExemptStage
{
    /// <inheritdoc />
    public string Stage => PackageExportJobs.Stage;

    /// <inheritdoc />
    public ResourcePool Pool => ResourcePool.Io;

    /// <inheritdoc />
    public async Task HandleAsync(WorkItemContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!Guid.TryParse(context.WorkItem.Payload, out var id) || exports.Find(id) is not { } request)
        {
            // The request lived in an earlier run of the app (user's choice, 2026-12-20: don't start it again by itself).
            throw new PackageExportException("The export was interrupted when the app closed. Start it again.");
        }

        var started = Stopwatch.GetTimestamp();
        var progress = new Progress(exports);
        LibraryPackageResult result;
        try
        {
            result = request.Format == ExportFormat.Package
                ? await context.Library.PackageWriter
                    .WriteAsync(request.Options, request.DestinationPath, progress, cancellationToken)
                    .ConfigureAwait(false)
                : await FlatExportWriter
                    .WriteAsync(context.Library, request.Format, request.Options, request.DestinationPath, progress, cancellationToken)
                    .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled or paused: the request stays, so a resumed export runs again.
            logger.LogInformation("The package export of {Library} was stopped", context.Library.Library.Name);
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "The package export of {Library} failed", context.Library.Library.Name);
            exports.End(id, new PackageExportOutcome(request.DestinationPath, null, ex.Message));

            // Without the inner exception, so the failure isn't classified as transient and retried.
            throw new PackageExportException($"The export failed: {ex.Message}");
        }

        exports.End(id, new PackageExportOutcome(request.DestinationPath, result));
        logger.LogInformation(
            "Exported {Count} items of {Library} to a {Size}-byte package in {ElapsedMs} ms (package {PackageId})",
            result.ItemCount,
            context.Library.Library.Name,
            result.SizeBytes,
            (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            result.PackageId);
    }

    // Reports on the writer's thread, without a synchronisation context.
    private sealed class Progress(PackageExports exports) : IProgress<LibraryPackageProgress>
    {
        public void Report(LibraryPackageProgress value) => exports.Report(value);
    }
}

/// <summary>
/// A package export that failed for good.
/// </summary>
public sealed class PackageExportException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PackageExportException"/> class.
    /// </summary>
    public PackageExportException()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PackageExportException"/> class.
    /// </summary>
    /// <param name="message">What failed.</param>
    public PackageExportException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PackageExportException"/> class.
    /// </summary>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The cause.</param>
    public PackageExportException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
