using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Import;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Maintenance;

namespace MediaFileClassifier.Ui.Backups;

/// <summary>
/// The Library menu's backup commands (E02-S09).
/// </summary>
/// <param name="session">Tells whether a library is open.</param>
/// <param name="runner">The backup.</param>
/// <param name="dialogs">Opens the windows.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="imports">The metadata import, which a backup waits for.</param>
/// <param name="maintenance">The other library tasks, which a backup waits for.</param>
public sealed class BackupCommands(
    ILibrarySession session,
    LibraryBackupRunner runner,
    IBackupDialogs dialogs,
    Localizer localizer,
    MetadataImportRunner? imports = null,
    MaintenanceRunner? maintenance = null) : ICommandContributor
{
    /// <summary>The ID of Back up library….</summary>
    public const string BackUp = "library.back-up";

    /// <summary>The ID of Restore library….</summary>
    public const string Restore = "library.restore";

    /// <inheritdoc />
    public void Register(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        AppCommand[] commands =
        [
            registry.Add(new AppCommand(BackUp, CommandGroups.Library, 130, "Command_BackUpLibrary", dialogs.ShowBackUpAsync)
            {
                IconKey = "Icon.Download",
                WhyDisabled = WhyBackUpDisabled,
            }),
            registry.Add(new AppCommand(Restore, CommandGroups.Library, 131, "Command_RestoreLibrary", dialogs.ShowRestoreAsync)
            {
                IconKey = "Icon.History",
                WhyDisabled = WhyRestoreDisabled,
            }),
        ];

        void Refresh() => UiDispatch.Post(() =>
        {
            foreach (var command in commands)
            {
                command.Refresh();
            }
        });

        session.CurrentChanged += (_, _) => Refresh();
        runner.Changed += (_, _) => Refresh();
        if (imports is not null)
        {
            imports.Changed += (_, _) => Refresh();
        }

        if (maintenance is not null)
        {
            maintenance.Changed += (_, _) => Refresh();
        }
    }

    private string? WhyRestoreDisabled()
    {
        if (session.Current is null)
        {
            return localizer.Get("Command_NoLibraryOpen");
        }

        return imports?.State == ImportRunState.Running ? localizer.Get("Backup_Disabled_Import") : null;
    }

    private string? WhyBackUpDisabled()
    {
        if (session.Current is null)
        {
            return localizer.Get("Command_NoLibraryOpen");
        }

        // While a backup runs the command opens its window.
        if (runner.State == BackupRunState.Running)
        {
            return null;
        }

        if (imports?.State == ImportRunState.Running)
        {
            return localizer.Get("Backup_Disabled_Import");
        }

        return maintenance?.Current is not null ? localizer.Get("Backup_Disabled_Task") : null;
    }
}
