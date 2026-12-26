using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Import;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.Backups;

/// <summary>
/// The Library menu's backup commands (E02-S09).
/// </summary>
/// <param name="session">Tells whether a library is open.</param>
/// <param name="runner">The backup.</param>
/// <param name="dialogs">Opens the windows.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="imports">The metadata import, which a restore waits for.</param>
public sealed class BackupCommands(
    ILibrarySession session,
    LibraryBackupRunner runner,
    IBackupDialogs dialogs,
    Localizer localizer,
    MetadataImportRunner? imports = null) : ICommandContributor
{
    /// <summary>The ID of Back up library….</summary>
    public const string BackUp = "library.back-up";

    /// <summary>The ID of Restore library….</summary>
    public const string Restore = "library.restore";

    /// <inheritdoc />
    public void Register(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        runner.Watch();

        AppCommand[] commands =
        [
            registry.Add(new AppCommand(BackUp, CommandGroups.Library, 130, "Command_BackUpLibrary", dialogs.ShowBackUpAsync)
            {
                IconKey = "Icon.Download",
                WhyDisabled = WhyBackUpDisabled,
            }),
            registry.Add(new AppCommand(Restore, CommandGroups.Library, 131, "Command_RestoreLibrary", RestoreAsync)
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
    }

    // Without a library there is nothing to restore over, so the backup becomes a new library.
    private Task RestoreAsync() => session.Current is null ? dialogs.ShowRestoreAsNewAsync(null) : dialogs.ShowRestoreAsync();

    private string? WhyRestoreDisabled()
    {
        return session.Current is not null && imports?.State == ImportRunState.Running ? localizer.Get("Backup_Disabled_Import") : null;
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

        return runner.BlockedReason;
    }
}
