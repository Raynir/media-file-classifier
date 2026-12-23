using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Export;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Import;

/// <summary>
/// The commands of the metadata import (E07-S09): Library ▸ Import metadata…, off with no library open and while an
/// import or export runs, and two hidden commands for the import's toasts.
/// </summary>
/// <param name="dialog">Shows the import dialog.</param>
/// <param name="runner">Runs the import.</param>
/// <param name="exports">Says whether an export runs.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="files">The Open dialog, or <see langword="null"/> where there's none.</param>
/// <param name="session">Holds the open library, or <see langword="null"/> where there's none.</param>
/// <param name="pages">Shows the Report page, or <see langword="null"/> where there's none.</param>
/// <param name="logger">Logs a failure to open the dialog.</param>
public sealed partial class ImportMetadataCommands(
    IImportMetadataDialog dialog,
    MetadataImportRunner runner,
    MetadataExportRunner exports,
    Localizer localizer,
    IFileDialogs? files = null,
    ILibrarySession? session = null,
    ILogger<ImportMetadataCommands>? logger = null,
    Lazy<BrowserPages>? pages = null) : ICommandContributor
{
    /// <summary>Command ID: choose a package and open the import dialog.</summary>
    public const string ImportMetadata = "library.import-metadata";

    /// <summary>Command ID: open the report (the done toast's action).</summary>
    public const string OpenReportFromToast = "import.open-report";

    /// <summary>Command ID: open the dialog on how the last import ended (the failure toast's action).</summary>
    public const string ShowDetails = "import.show-details";

    /// <summary>Command ID: show the report of the last import.</summary>
    public const string LastReport = "library.last-import-report";

    private readonly ILogger log = logger ?? NullLogger<ImportMetadataCommands>.Instance;
    private bool hasReport;

    /// <summary>
    /// Gets what the Open dialog asks for.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <returns>The request.</returns>
    internal static OpenFileRequest OpenRequest(Localizer localizer) =>
        new(localizer.Get("Import_Title"), [new FileTypeFilter(localizer.Get("Export_FileType_Package"), ["*.mfcpkg"])]);

    /// <inheritdoc />
    public void Register(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        if (pages is not null)
        {
            runner.OpenReport = () => pages.Value.ShowImportReport();
        }

        runner.Start();
        var import = registry.Add(new AppCommand(ImportMetadata, CommandGroups.Library, 245, "Command_ImportMetadata", OpenAsync)
        {
            IconKey = "Icon.FolderOpen",
            WhyDisabled = WhyDisabled,
        });
        registry.Add(new AppCommand(OpenReportFromToast, CommandGroups.ShortcutOnly, 0, "Import_OpenReport", () =>
        {
            runner.OpenReport?.Invoke();
            return Task.CompletedTask;
        }));
        registry.Add(new AppCommand(ShowDetails, CommandGroups.ShortcutOnly, 0, "Import_Failed_Details",
            // The toast stays when the library changes or the failure was seen: then there's nothing left to show.
            () => runner.State == ImportRunState.Idle ? Task.CompletedTask : dialog.ShowAsync(null)));
        var last = pages is null ? null : registry.Add(new AppCommand(LastReport, CommandGroups.Library, 246, "Command_LastImportReport", () => pages.Value.ShowImportReport())
        {
            AppliesTo = () => hasReport,
            WhyDisabled = () => session?.Current is null ? localizer.Get("Command_NoLibraryOpen") : null,
        });
        _ = ReadReportAsync(last);
        runner.Changed += (_, _) =>
        {
            import.Refresh();
            _ = ReadReportAsync(last);
        };
        exports.Changed += (_, _) => import.Refresh();
        if (session is not null)
        {
            session.CurrentChanged += (_, _) => UiDispatch.Post(() =>
            {
                import.Refresh();
                _ = ReadReportAsync(last);
            });
        }
    }

    // Whether the open library has a report, read again when the library or the import's state changes.
    private async Task ReadReportAsync(AppCommand? command)
    {
        if (command is null)
        {
            return;
        }

        var library = session?.Current;
        var found = false;
        try
        {
            found = library is not null && await library.ImportReport.GetAsync() is not null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogReportFailed(log, ex);
        }

        // Another library opened meanwhile: its own read follows.
        if (library != session?.Current)
        {
            return;
        }

        hasReport = found;
        command.Refresh();
    }

    private async Task OpenAsync()
    {
        try
        {
            if (files is not null && await files.PickOpenFileAsync(OpenRequest(localizer)) is { } path)
            {
                await dialog.ShowAsync(path);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogOpenFailed(log, ex);
        }
    }

    private string? WhyDisabled()
    {
        if (session?.Current is null)
        {
            return localizer.Get("Command_NoLibraryOpen");
        }

        if (runner.State == ImportRunState.Running)
        {
            return localizer.Get("Import_AlreadyRunning");
        }

        return exports.State == ExportRunState.Running ? localizer.Get("Export_AlreadyRunning") : null;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't open the import dialog")]
    private static partial void LogOpenFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't read whether there is an import report")]
    private static partial void LogReportFailed(ILogger logger, Exception exception);
}
