using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Export;
using MediaFileClassifier.UseCases.Browsing.Selection;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Export;

/// <summary>
/// The commands that open the export dialog (E07-S08-T02, D924): Library ▸ Export metadata…, Item ▸ Export
/// selection… (Manage folders' Export this folder… opens the dialog itself). They are off with
/// no library open and while an export runs. Two hidden commands serve the export's toasts.
/// </summary>
/// <param name="selection">The media browser's selection.</param>
/// <param name="sender">Sends the use cases.</param>
/// <param name="dialog">Shows the dialog.</param>
/// <param name="runner">Runs the export.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="session">Holds the open library, or <see langword="null"/> where there's none.</param>
/// <param name="logger">Logs a failure to open the dialog.</param>
public sealed partial class ExportMetadataCommands(
    SelectionModel selection,
    ISender sender,
    IExportMetadataDialog dialog,
    MetadataExportRunner runner,
    Localizer localizer,
    ILibrarySession? session = null,
    ILogger<ExportMetadataCommands>? logger = null) : ICommandContributor
{
    /// <summary>Command ID: open the export dialog for the whole library.</summary>
    public const string ExportMetadata = "library.export-metadata";

    /// <summary>Command ID: open the export dialog for the current selection.</summary>
    public const string ExportSelection = "item.export-selection";

    /// <summary>Command ID: show the exported file in the file manager (the done toast's action).</summary>
    public const string RevealFile = "export.reveal-file";

    /// <summary>Command ID: open the export dialog on how the last export ended (the failure toast's action).</summary>
    public const string ShowDetails = "export.show-details";

    private readonly ILogger log = logger ?? NullLogger<ExportMetadataCommands>.Instance;

    /// <inheritdoc />
    public void Register(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        runner.Start();
        AppCommand[] commands =
        [
            registry.Add(new AppCommand(ExportMetadata, CommandGroups.Library, 240, "Command_ExportMetadata", () => OpenAsync(PackageScope.Library))
            {
                IconKey = "Icon.Download",
                WhyDisabled = WhyDisabled,
            }),
            registry.Add(new AppCommand(ExportSelection, CommandGroups.Item, 940, "Command_ExportSelection", () => OpenAsync(PackageScope.Selection))
            {
                IconKey = "Icon.Download",
                AppliesTo = () => selection.Count > 0,
                WhyDisabled = WhyDisabled,
            }),
            registry.Add(new AppCommand(RevealFile, CommandGroups.ShortcutOnly, 0, "Export_ShowInFolder", () => runner.RevealAsync())),
            registry.Add(new AppCommand(ShowDetails, CommandGroups.ShortcutOnly, 0, "Export_Failed_Details", () => OpenAsync(PackageScope.Library))),
        ];
        runner.Changed += (_, _) =>
        {
            foreach (var command in commands)
            {
                command.Refresh();
            }
        };
        if (session is not null)
        {
            session.CurrentChanged += (_, _) => UiDispatch.Post(() =>
            {
                foreach (var command in commands)
                {
                    command.Refresh();
                }
            });
        }
    }

    /// <summary>
    /// Opens the dialog with a scope; the selection, if there is one, is offered whatever the scope.
    /// </summary>
    /// <param name="scope">The scope to start on.</param>
    /// <returns>A task that completes when the dialog closes.</returns>
    public async Task OpenAsync(PackageScope scope)
    {
        try
        {
            var ids = selection.Count > 0
                ? await sender.Send(new ResolveItemSelectionQuery(selection.Snapshot()))
                : [];
            await OpenAsync(new ExportPreset(ids.Count == 0 && scope == PackageScope.Selection ? PackageScope.Library : scope, null, ids));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogOpenFailed(log, ex);
        }
    }

    private Task OpenAsync(ExportPreset preset) => dialog.ShowAsync(preset);

    private string? WhyDisabled()
    {
        if (session?.Current is null)
        {
            return localizer.Get("Command_NoLibraryOpen");
        }

        return runner.State == ExportRunState.Running ? localizer.Get("Export_AlreadyRunning") : null;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't open the export dialog")]
    private static partial void LogOpenFailed(ILogger logger, Exception exception);
}
