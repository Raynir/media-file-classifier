using MediaFileClassifier.Infrastructure.Abstractions.Diagnostics;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Diagnostics.PrepareCrashReport;

/// <summary>
/// Handles <see cref="PrepareCrashReportCommand"/>.
/// </summary>
/// <param name="marker">The unclean-exit markers.</param>
/// <param name="store">The saved reports.</param>
/// <param name="builder">Builds the report.</param>
/// <param name="settings">Holds <see cref="DiagnosticsSettings.OfferCrashReport"/>.</param>
/// <param name="clock">The clock.</param>
/// <param name="logger">Logger.</param>
public sealed partial class PrepareCrashReportCommandHandler(
    IRunMarker marker,
    ICrashReportStore store,
    DiagnosticsReportBuilder builder,
    ISettingsStore settings,
    TimeProvider clock,
    ILogger<PrepareCrashReportCommandHandler> logger)
    : IRequestHandler<PrepareCrashReportCommand, CrashReport?>
{
    /// <inheritdoc />
    /// <returns>The report to offer, or <see langword="null"/> when there is none or the offer is off.</returns>
    public async Task<CrashReport?> Handle(PrepareCrashReportCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var now = clock.GetUtcNow();
        try
        {
            var deleted = store.DeleteOlderThan(now.AddDays(-ICrashReportStore.RetentionDays));
            if (deleted > 0)
            {
                LogOldReportsDeleted(deleted);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogPruneFailed(ex);
        }

        if (marker.UncleanExits.Count == 0)
        {
            return null;
        }

        var exit = marker.UncleanExits[^1];
        LogUncleanExit(exit.StartedAt, exit.Version);
        if (!settings.Get(DiagnosticsSettings.OfferCrashReport))
        {
            marker.Acknowledge();
            return null;
        }

        // The run's log ends where this run's begins.
        var report = await builder.BuildAsync(exit.Version, request.Text, exit.StartedAt, marker.StartedAt ?? now, now, cancellationToken).ConfigureAwait(false);
        string? file = null;
        try
        {
            file = store.Save(exit.StartedAt, report.Text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The card still offers the report; only the copy kept on disk is missing.
            LogSaveFailed(ex);
        }

        marker.Acknowledge();
        return new CrashReport(exit.StartedAt, exit.Version, report, file);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The run started at {StartedAt} (version {Version}) didn't close properly")]
    private partial void LogUncleanExit(DateTimeOffset startedAt, string version);

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} crash reports older than 30 days")]
    private partial void LogOldReportsDeleted(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't delete the old crash reports")]
    private partial void LogPruneFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't save the crash report")]
    private partial void LogSaveFailed(Exception exception);
}
