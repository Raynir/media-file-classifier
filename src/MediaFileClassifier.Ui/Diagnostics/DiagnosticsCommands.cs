using MediaFileClassifier.Ui.About;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Diagnostics.CollectDiagnostics;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Diagnostics;

/// <summary>
/// Help › Copy diagnostics (E19-S08-T03, D854): puts the redacted report with the current log's last lines on the
/// clipboard in one click, with no dialog, and says so in a toast.
/// </summary>
/// <param name="sender">Sends the collect query.</param>
/// <param name="clipboard">The clipboard.</param>
/// <param name="notifications">Shows the toast.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="version">The running app's version.</param>
/// <param name="logger">Logger, or <see langword="null"/> for none.</param>
public sealed partial class DiagnosticsCommands(
    ISender sender,
    ITextClipboard clipboard,
    INotificationService notifications,
    Localizer localizer,
    AppVersion version,
    ILogger<DiagnosticsCommands>? logger = null) : ICommandContributor
{
    private readonly ILogger log = (ILogger?)logger ?? NullLogger.Instance;

    /// <summary>Command ID: copy the diagnostics.</summary>
    public const string CopyDiagnostics = "help.copy-diagnostics";

    /// <inheritdoc />
    public void Register(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        registry.Add(new AppCommand(CopyDiagnostics, CommandGroups.Help, HelpOrder.CopyDiagnostics, "Command_CopyDiagnostics", CopyAsync)
        {
            IconKey = "Icon.Copy",
            InContextMenu = false,
        });
    }

    /// <summary>
    /// Collects the diagnostics and copies them.
    /// </summary>
    /// <returns>A task that completes when the toast is shown.</returns>
    public async Task CopyAsync()
    {
        try
        {
            var report = await sender.Send(new CollectDiagnosticsQuery(version.Text, DiagnosticsTexts.From(localizer)));
            await clipboard.SetTextAsync(report.Text);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogCopyFailed(log, ex);
            notifications.Notify(new Notification(
                localizer.Get("Diagnostics_Failed"),
                NotificationSeverity.Error,
                new NotificationAction(localizer.Get("Command_OpenLogFolder"), ShellCommands.OpenLogFolder) { IsLasting = true }) { IsAboutApp = true });
            return;
        }

        // The answer to a click, shown even while informational notifications are off: nothing else shows that it
        // worked (E19-S08-T03).
        notifications.Notify(new Notification(localizer.Get("Diagnostics_Copied"), NotificationSeverity.Info, AlwaysShow: true));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Couldn't copy the diagnostics")]
    private static partial void LogCopyFailed(ILogger logger, Exception exception);
}
