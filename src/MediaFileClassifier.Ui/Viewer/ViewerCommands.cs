using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Ui.ViewModels.Viewer;

namespace MediaFileClassifier.Ui.Viewer;

/// <summary>
/// The full-screen viewer's commands (E14-S08): "View full screen" in the Item and context menus, and the keys that work
/// while the viewer is open.
/// </summary>
/// <param name="selection">The media browser's selection.</param>
/// <param name="regions">What the window shows.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="viewer">Gets the viewer.</param>
/// <param name="opener">Gets what opens items, so the search history counts the item.</param>
public sealed class ViewerCommands(
    SelectionModel selection,
    ShellRegions regions,
    Localizer localizer,
    Func<ViewerViewModel> viewer,
    Func<IItemOpener> opener) : ICommandContributor
{
    /// <summary>Command ID: view the focused item full screen.</summary>
    public const string Open = "viewer.open";

    /// <summary>Command ID: switch the viewer between the screen and the app window.</summary>
    public const string ToggleFullScreen = "viewer.toggle-full-screen";

    /// <summary>Command ID: leave the viewer.</summary>
    public const string Close = "viewer.close";

    /// <summary>Command ID: play or pause the video or animation.</summary>
    public const string Play = "viewer.play";

    /// <summary>Command ID: mute or unmute.</summary>
    public const string Mute = "viewer.mute";

    /// <summary>Command ID: the previous frame of an animated image.</summary>
    public const string PreviousFrame = "viewer.previous-frame";

    /// <summary>Command ID: the next frame of an animated image.</summary>
    public const string NextFrame = "viewer.next-frame";

    /// <summary>Command ID: 5 seconds back in a video.</summary>
    public const string SkipBack = "viewer.skip-back";

    /// <summary>Command ID: 5 seconds forward in a video.</summary>
    public const string SkipForward = "viewer.skip-forward";

    /// <inheritdoc />
    public void Register(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        var open = registry.Add(new AppCommand(Open, CommandGroups.Item, 10, "Command_ViewFullScreen", OpenFocusedAsync)
        {
            IconKey = "Icon.FullScreen",
            AppliesTo = () => selection.Count > 0 && selection.FocusedId is not null
                && regions is { Browser: ThumbnailGridViewModel, IsFullWindow: false, Viewer: null },
        });
        selection.Changed += (_, _) => open.Refresh();
        regions.PropertyChanged += (_, _) => open.Refresh();

        Add(ToggleFullScreen, 10, "Command_ViewerFillWindow", () => viewer().ToggleFullScreen());
        Add(Close, 20, "Command_ViewerClose", () => viewer().Close());
        Add(Play, 30, "Command_ViewerPlay", () => viewer().TogglePlay());
        Add(Mute, 40, "Command_ViewerMute", () => viewer().ToggleMute());
        Add(PreviousFrame, 50, "Command_ViewerPreviousFrame", () => viewer().StepFrame(forward: false));
        Add(NextFrame, 60, "Command_ViewerNextFrame", () => viewer().StepFrame(forward: true));
        Add(SkipBack, 70, "Command_ViewerSkipBack", () => viewer().Skip(forward: false));
        Add(SkipForward, 80, "Command_ViewerSkipForward", () => viewer().Skip(forward: true));

        void Add(string id, int order, string label, Action execute) => registry.Add(
            new AppCommand(id, CommandGroups.ShortcutOnly, order, label, execute)
            {
                AppliesTo = () => regions.Viewer is not null,
                DynamicLabel = id == ToggleFullScreen ? FullScreenLabel : null,
            });
    }

    private string FullScreenLabel() =>
        localizer.Get(regions.IsViewerFullScreen ? "Viewer_FillWindow" : "Viewer_FullScreen");

    private Task OpenFocusedAsync() => selection.FocusedId is { } id ? opener().ViewAsync(id) : Task.CompletedTask;
}
