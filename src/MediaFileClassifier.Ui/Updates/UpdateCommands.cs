using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Updates;

namespace MediaFileClassifier.Ui.Updates;

/// <summary>
/// The update commands (E19-S05, design 2.3): Help › "Update 1.6.1 available…" while an update is pending, Help ›
/// "Check for updates…" in builds that can update, and the toasts' actions, which no menu lists.
/// </summary>
public sealed class UpdateCommands : ICommandContributor
{
    /// <summary>Opens the card at the update's state; shown only while an update is pending.</summary>
    public const string ShowUpdate = "help.update";

    /// <summary>Checks now and shows the result.</summary>
    public const string CheckForUpdates = "help.check-for-updates";

    /// <summary>The announcement toast's View update.</summary>
    public const string View = "update.view";

    /// <summary>The countdown toast's Restart now.</summary>
    public const string RestartNow = "update.restart-now";

    /// <summary>The "Updated to" toast's What's new.</summary>
    public const string WhatsNew = "update.whats-new";

    private readonly UpdateService service;
    private readonly UpdateViewModel card;
    private readonly UpdateRestart restart;
    private readonly Localizer localizer;
    private readonly Action<Action> post;

    /// <summary>
    /// Initializes a new instance of the <see cref="UpdateCommands"/> class.
    /// </summary>
    /// <param name="service">The update service.</param>
    /// <param name="card">The update card.</param>
    /// <param name="restart">Restarts into the update.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="post">Runs an action on the UI thread; tests run it at once.</param>
    public UpdateCommands(UpdateService service, UpdateViewModel card, UpdateRestart restart, Localizer localizer, Action<Action>? post = null)
    {
        this.service = service;
        this.card = card;
        this.restart = restart;
        this.localizer = localizer;
        this.post = post ?? (action => UiDispatch.Post(action));
    }

    /// <inheritdoc />
    public void Register(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        var show = registry.Add(new AppCommand(ShowUpdate, CommandGroups.Help, HelpOrder.UpdateAvailable, "Command_UpdateAvailable", card.ShowAsync)
        {
            IconKey = "Icon.Download",
            InContextMenu = false,
            ShownWhen = () => service.HasPending,
            DynamicLabel = PendingLabel,
        });
        var check = registry.Add(new AppCommand(CheckForUpdates, CommandGroups.Help, HelpOrder.CheckForUpdates, "Command_CheckForUpdates", card.CheckAsync)
        {
            InContextMenu = false,

            // A development build can't update itself (user, 2026-12-17).
            ShownWhen = () => service.CanUpdate,
        });
        registry.Add(new AppCommand(View, CommandGroups.Help, HelpOrder.CheckForUpdates + 10, "Command_ViewUpdate", card.ShowAsync) { IsVisible = false });
        registry.Add(new AppCommand(RestartNow, CommandGroups.Help, HelpOrder.CheckForUpdates + 20, "Update_RestartNow", restart.RestartAsync) { IsVisible = false });
        registry.Add(new AppCommand(WhatsNew, CommandGroups.Help, HelpOrder.CheckForUpdates + 30, "Update_WhatsNew", () => card.ShowWhatsNew(service.CurrentVersion)) { IsVisible = false });
        service.Changed += (_, _) => post(() =>
        {
            show.Refresh();
            check.Refresh();
        });
    }

    private string? PendingLabel() => service.State switch
    {
        UpdateState.Ready => localizer.Get("Command_UpdateRestart"),
        UpdateState.Downloading => localizer.Format("Command_UpdateDownloading", service.DownloadPercent),
        _ when service.Update is { } update => localizer.Format("Command_UpdateAvailable", update.Version),
        _ => null,
    };
}
