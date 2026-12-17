using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Diagnostics.PrepareCrashReport;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Diagnostics;

/// <summary>
/// Offers the crash report once the app is up (E19-S08-T01, D852): after the main window shows and the last library
/// opened (or the Welcome view is up), never before, so the card never blocks the start.
/// </summary>
/// <param name="sender">Sends the prepare command.</param>
/// <param name="card">The card.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="logger">Logger, or <see langword="null"/> for none.</param>
public sealed partial class CrashReportPresenter(ISender sender, CrashReportViewModel card, Localizer localizer, ILogger<CrashReportPresenter>? logger = null)
{
    private readonly ILogger log = (ILogger?)logger ?? NullLogger.Instance;

    /// <summary>
    /// Waits for the startup to finish, then prepares the report and shows the card if there is one.
    /// </summary>
    /// <param name="startup">Completes when the last library opened, or the attempt ended.</param>
    /// <returns>A task that completes when the card is shown, or there was nothing to show.</returns>
    public async Task ShowAfterAsync(Task startup)
    {
        ArgumentNullException.ThrowIfNull(startup);

        try
        {
            await startup;
        }
        catch (Exception ex)
        {
            // The library's own failure is reported where it opens; the report is still offered.
            LogStartupFailed(log, ex);
        }

        try
        {
            if (await sender.Send(new PrepareCrashReportCommand(DiagnosticsTexts.From(localizer))) is { } report)
            {
                card.Show(report);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogPrepareFailed(log, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The startup failed before the crash report could be offered")]
    private static partial void LogStartupFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Couldn't prepare the crash report")]
    private static partial void LogPrepareFailed(ILogger logger, Exception exception);
}
