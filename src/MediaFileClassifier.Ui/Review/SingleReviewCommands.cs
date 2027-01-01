using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.ViewModels.Review;

namespace MediaFileClassifier.Ui.Review;

/// <summary>
/// The commands of Single review (E08-S02-T02), registered with the shortcut system so the keys in
/// <see cref="Shortcuts.DefaultKeymap"/> can be rebound (E16-S04) and show in the shortcut reference. They apply only
/// while Single review is open and the action fits the state.
/// </summary>
/// <param name="review">The Single review view model, created when Single review is first opened, so the commands don't build it (and the preview machinery it needs) while the app starts.</param>
/// <param name="grid">The review grid. While Single review is not open, the action keys (A, X, R, Ctrl+Z, Esc) act on its selection (E08-S04-T02).</param>
public sealed class SingleReviewCommands(Lazy<SingleReviewViewModel> review, ReviewGridViewModel? grid = null) : ICommandContributor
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

        Add(registry, Accept, 10, "Command_Single_Accept", () => Open is null ? grid!.AcceptAsync() : Model.AcceptCommand.ExecuteAsync(null), () => Open is { } m ? m.AcceptCommand.CanExecute(null) : GridOpen is { CanAccept: true }, "Command_Single_Accept");
        Add(registry, Edit, 20, "Command_Single_Edit", () => Model.EditCommand.Execute(null), () => Open is { } m && m.EditCommand.CanExecute(null), "Command_Single_Edit");
        Add(registry, Skip, 30, "Command_Single_Skip", () => Model.SkipCommand.ExecuteAsync(null), () => Open is { } m && m.SkipCommand.CanExecute(null), "Command_Single_Skip");
        Add(registry, Reject, 40, "Command_Single_Reject", () => Open is null ? grid!.RejectAsync() : Model.RejectCommand.ExecuteAsync(null), () => Open is { } m ? m.RejectCommand.CanExecute(null) : GridOpen is { CanAct: true }, "Command_Single_Reject");
        Add(registry, Previous, 50, "Command_Single_Previous", () => Model.PreviousCommand.ExecuteAsync(null), () => Open is { } m && m.PreviousCommand.CanExecute(null), "Command_Single_Previous");
        Add(registry, Reanalyze, 45, "Command_Single_Reanalyze", () => Open is null ? grid!.ReanalyzeAsync() : Model.ReanalyzeCommand.ExecuteAsync(null), () => Open is { } m ? m.ReanalyzeCommand.CanExecute(null) : GridOpen is { CanAct: true }, "Palette_ReanalyzeReview");
        Add(registry, Undo, 48, "Command_Single_Undo", () => Open is null ? grid!.UndoAsync() : Model.UndoCommand.ExecuteAsync(null), () => Open is { } m ? m.UndoCommand.CanExecute(null) : GridOpen is { CanUndo: true }, "Command_Single_Undo");
        Add(registry, Leave, 60, "Command_Single_Grid", EscapeAsync, () => Open is not null || GridOpen is { HasSelection: true } or { IsAsking: true });
        Add(registry, Grid, 70, "Command_Single_Grid", () => Open is null ? SwitchToSingle() : Model.LeaveAsync(), () => Open is { } m ? m is { IsEditing: false } : GridOpen is { Tiles.Count: > 0, IsActing: false });
        Add(registry, Save, 80, "Command_SaveMetadata", () => Model.SaveEditAsync(), () => Open is { IsEditing: true });
        Add(registry, ToggleZoom, 90, "Command_Single_ToggleZoom", () => Model.ToggleZoom(), () => Open is { HasItem: true });
        Add(registry, Play, 100, "Command_Single_Play", () => Model.TogglePlay(), () => Open is { Video.IsActive: true });
    }

    // The model only once it exists and Single review is open; asking never creates it.
    private SingleReviewViewModel? Open => review.IsValueCreated && review.Value.IsActive ? review.Value : null;

    private SingleReviewViewModel Model => review.Value;

    // The grid while it is open and Single review is not: the keys then act on its selection.
    private ReviewGridViewModel? GridOpen => Open is null && grid is { IsActive: true } ? grid : null;

    private Task SwitchToSingle()
    {
        grid?.OpenSelected();
        return Task.CompletedTask;
    }

    private Task EscapeAsync()
    {
        if (Open is not null)
        {
            return Model.EscapeAsync();
        }

        if (grid is { IsAsking: true })
        {
            grid.CancelPending();
        }
        else
        {
            grid?.ClearSelection();
        }

        return Task.CompletedTask;
    }

    private static AppCommand Add(CommandRegistry registry, string id, int order, string labelKey, Func<Task> run, Func<bool> applies, string? paletteLabel = null) =>
        registry.Add(new AppCommand(id, CommandGroups.ShortcutOnly, order, labelKey, run)
        {
            InContextMenu = false,
            AppliesTo = applies,
            PaletteLabelKey = paletteLabel,
            PaletteGroupKey = paletteLabel is null ? null : "Palette_Review",
        });

    private static AppCommand Add(CommandRegistry registry, string id, int order, string labelKey, Action run, Func<bool> applies, string? paletteLabel = null) =>
        Add(registry, id, order, labelKey, () =>
        {
            run();
            return Task.CompletedTask;
        }, applies, paletteLabel);
}
