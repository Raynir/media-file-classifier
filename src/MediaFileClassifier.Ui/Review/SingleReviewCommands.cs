using Avalonia.Threading;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.ViewModels.Review;

namespace MediaFileClassifier.Ui.Review;

/// <summary>
/// The commands of Single review (E08-S02-T02), registered with the shortcut system so the keys in
/// <see cref="Shortcuts.DefaultKeymap"/> can be rebound (E16-S04) and show in the shortcut reference. They apply only
/// while Single review is open and the action fits the state.
/// </summary>
/// <param name="review">The Single review view model.</param>
public sealed class SingleReviewCommands(Func<SingleReviewViewModel> review) : ICommandContributor
{
    /// <summary>The Accept command ID.</summary>
    public const string Accept = "review.accept";

    /// <summary>The Edit command ID.</summary>
    public const string Edit = "review.edit";

    /// <summary>The Skip command ID.</summary>
    public const string Skip = "review.skip";

    /// <summary>The Reject command ID.</summary>
    public const string Reject = "review.reject";

    /// <summary>The Previous command ID.</summary>
    public const string Previous = "review.previous";

    /// <summary>The leave command ID (Esc).</summary>
    public const string Leave = "review.leave";

    /// <summary>The back-to-grid command ID (G).</summary>
    public const string Grid = "review.grid";

    /// <summary>The save-edit command ID (Ctrl+Enter).</summary>
    public const string Save = "review.save";

    /// <summary>The Fit and 1:1 toggle command ID (Z).</summary>
    public const string ToggleZoom = "review.toggle-zoom";

    /// <summary>The play and pause command ID (Space).</summary>
    public const string Play = "review.play";

    /// <inheritdoc />
    public void Register(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        var commands = new[]
        {
            Add(registry, Accept, 10, "Command_Single_Accept", () => review().AcceptCommand.ExecuteAsync(null), () => review().AcceptCommand.CanExecute(null)),
            Add(registry, Edit, 20, "Command_Single_Edit", () => review().EditCommand.Execute(null), () => review().EditCommand.CanExecute(null)),
            Add(registry, Skip, 30, "Command_Single_Skip", () => review().SkipCommand.ExecuteAsync(null), () => review().SkipCommand.CanExecute(null)),
            Add(registry, Reject, 40, "Command_Single_Reject", () => review().RejectCommand.ExecuteAsync(null), () => review().RejectCommand.CanExecute(null)),
            Add(registry, Previous, 50, "Command_Single_Previous", () => review().PreviousCommand.ExecuteAsync(null), () => review().PreviousCommand.CanExecute(null)),
            Add(registry, Leave, 60, "Command_Single_Grid", () => review().EscapeAsync(), () => review().IsActive),
            Add(registry, Grid, 70, "Command_Single_Grid", () => review().LeaveAsync(), () => review().IsActive && !review().IsEditing),
            Add(registry, Save, 80, "Command_SaveMetadata", () => review().SaveEditAsync(), () => review().IsActive && review().IsEditing),
            Add(registry, ToggleZoom, 90, "Command_Single_ToggleZoom", () => review().ToggleZoom(), () => review().IsActive && review().HasItem),
            Add(registry, Play, 100, "Command_Single_Play", () => review().TogglePlay(), () => review().IsActive && review().Video is { IsActive: true }),
        };

        // The view model is created with the app, so its state changes are followed from here.
        review().PropertyChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            foreach (var command in commands)
            {
                command.Refresh();
            }
        });
    }

    private static AppCommand Add(CommandRegistry registry, string id, int order, string labelKey, Func<Task> run, Func<bool> applies) =>
        registry.Add(new AppCommand(id, CommandGroups.ShortcutOnly, order, labelKey, run) { InContextMenu = false, AppliesTo = applies });

    private static AppCommand Add(CommandRegistry registry, string id, int order, string labelKey, Action run, Func<bool> applies) =>
        registry.Add(new AppCommand(id, CommandGroups.ShortcutOnly, order, labelKey, run) { InContextMenu = false, AppliesTo = applies });
}
