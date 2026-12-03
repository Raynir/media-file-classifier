using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.ViewModels.Review;

namespace MediaFileClassifier.Ui.Review;

/// <summary>
/// The commands of Single review (E08-S02-T02), registered with the shortcut system so the keys in
/// <see cref="Shortcuts.DefaultKeymap"/> can be rebound (E16-S04) and show in the shortcut reference. They apply only
/// while Single review is open and the action fits the state.
/// </summary>
/// <param name="review">The Single review view model, created when Single review is first opened, so the commands don't build it (and the preview machinery it needs) while the app starts.</param>
public sealed class SingleReviewCommands(Lazy<SingleReviewViewModel> review) : ICommandContributor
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

    /// <summary>The Re-analyze command ID.</summary>
    public const string Reanalyze = "review.reanalyze";

    /// <summary>The Undo command ID (Ctrl+Z).</summary>
    public const string Undo = "review.undo";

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

        Add(registry, Accept, 10, "Command_Single_Accept", () => Model.AcceptCommand.ExecuteAsync(null), () => Open is { } m && m.AcceptCommand.CanExecute(null));
        Add(registry, Edit, 20, "Command_Single_Edit", () => Model.EditCommand.Execute(null), () => Open is { } m && m.EditCommand.CanExecute(null));
        Add(registry, Skip, 30, "Command_Single_Skip", () => Model.SkipCommand.ExecuteAsync(null), () => Open is { } m && m.SkipCommand.CanExecute(null));
        Add(registry, Reject, 40, "Command_Single_Reject", () => Model.RejectCommand.ExecuteAsync(null), () => Open is { } m && m.RejectCommand.CanExecute(null));
        Add(registry, Previous, 50, "Command_Single_Previous", () => Model.PreviousCommand.ExecuteAsync(null), () => Open is { } m && m.PreviousCommand.CanExecute(null));
        Add(registry, Reanalyze, 45, "Command_Single_Reanalyze", () => Model.ReanalyzeCommand.ExecuteAsync(null), () => Open is { } m && m.ReanalyzeCommand.CanExecute(null));
        Add(registry, Undo, 48, "Command_Single_Undo", () => Model.UndoCommand.ExecuteAsync(null), () => Open is { } m && m.UndoCommand.CanExecute(null));
        Add(registry, Leave, 60, "Command_Single_Grid", () => Model.EscapeAsync(), () => Open is not null);
        Add(registry, Grid, 70, "Command_Single_Grid", () => Model.LeaveAsync(), () => Open is { IsEditing: false });
        Add(registry, Save, 80, "Command_SaveMetadata", () => Model.SaveEditAsync(), () => Open is { IsEditing: true });
        Add(registry, ToggleZoom, 90, "Command_Single_ToggleZoom", () => Model.ToggleZoom(), () => Open is { HasItem: true });
        Add(registry, Play, 100, "Command_Single_Play", () => Model.TogglePlay(), () => Open is { Video.IsActive: true });
    }

    // The model only once it exists and Single review is open; asking never creates it.
    private SingleReviewViewModel? Open => review.IsValueCreated && review.Value.IsActive ? review.Value : null;

    private SingleReviewViewModel Model => review.Value;

    private static AppCommand Add(CommandRegistry registry, string id, int order, string labelKey, Func<Task> run, Func<bool> applies) =>
        registry.Add(new AppCommand(id, CommandGroups.ShortcutOnly, order, labelKey, run) { InContextMenu = false, AppliesTo = applies });

    private static AppCommand Add(CommandRegistry registry, string id, int order, string labelKey, Action run, Func<bool> applies) =>
        registry.Add(new AppCommand(id, CommandGroups.ShortcutOnly, order, labelKey, run) { InContextMenu = false, AppliesTo = applies });
}
