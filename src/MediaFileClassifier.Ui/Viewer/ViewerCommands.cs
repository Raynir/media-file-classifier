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

    /// <summary>Command ID: start or stop the slideshow, opening the viewer for it.</summary>
    public const string Slideshow = "viewer.slideshow";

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

    public const string Previous = "viewer.previous";

    public const string Next = "viewer.next";

    public const string First = "viewer.first";

    public const string Last = "viewer.last";

    public const string ZoomIn = "viewer.zoom-in";

    public const string ZoomOut = "viewer.zoom-out";

    public const string Fit = "viewer.fit";

    public const string ActualSize = "viewer.actual-size";

    public const string MoveLeft = "viewer.move-left";

    public const string MoveRight = "viewer.move-right";

    public const string MoveUp = "viewer.move-up";

    public const string MoveDown = "viewer.move-down";

    public const string Metadata = "viewer.metadata";

    public const string Favorite = "viewer.favorite";

    public const string OpenDefaultApp = "viewer.open-default-app";

    /// <summary>Command ID: open the shown video in the chosen player (E14-S10).</summary>
    public const string OpenPlayer = "viewer.open-player";

    /// <inheritdoc />
    public void Register(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        var open = registry.Add(new AppCommand(Open, CommandGroups.Item, 110, "Command_ViewFullScreen", OpenFocusedAsync)
        {
            IconKey = "Icon.FullScreen",
            AppliesTo = () => selection.Count > 0 && selection.FocusedId is not null
                && regions is { Browser: ThumbnailGridViewModel, IsFullWindow: false, Viewer: null },
        });
        var slideshow = registry.Add(new AppCommand(Slideshow, CommandGroups.Item, 120, "Viewer_StartSlideshow", ToggleSlideshowAsync)
        {
            IconKey = "Icon.Play",
            AppliesTo = () => regions.Viewer is not null || open.AppliesTo!(),
            DynamicLabel = () => regions.Viewer is ViewerViewModel shown ? shown.SlideshowLabel : localizer.Get("Viewer_StartSlideshow"),
        });
        selection.Changed += (_, _) => Refresh();
        regions.PropertyChanged += (_, _) => Refresh();

        void Refresh()
        {
            open.Refresh();
            slideshow.Refresh();
        }

        Add(ToggleFullScreen, 10, "Command_ViewerFillWindow", () => viewer().ToggleFullScreen());
        Add(Close, 20, "Command_ViewerClose", () => viewer().Escape());
        Add(Play, 30, "Command_ViewerPlay", () => viewer().TogglePlay());
        Add(Mute, 40, "Command_ViewerMute", () => viewer().ToggleMute());
        Add(PreviousFrame, 50, "Command_ViewerPreviousFrame", () => viewer().StepFrame(forward: false));
        Add(NextFrame, 60, "Command_ViewerNextFrame", () => viewer().StepFrame(forward: true));
        Add(SkipBack, 70, "Command_ViewerSkipBack", () => viewer().Skip(forward: false));
        Add(SkipForward, 80, "Command_ViewerSkipForward", () => viewer().Skip(forward: true));
        Add(Previous, 90, "Viewer_Previous", () => _ = viewer().PreviousAsync());
        Add(Next, 100, "Viewer_Next", () => _ = viewer().NextAsync());
        Add(First, 110, "Command_ViewerFirst", () => _ = viewer().FirstAsync());
        Add(Last, 120, "Command_ViewerLast", () => _ = viewer().LastAsync());
        Add(ZoomIn, 130, "Viewer_ZoomIn", () => viewer().Zoom(ViewerZoom.In));
        Add(ZoomOut, 140, "Viewer_ZoomOut", () => viewer().Zoom(ViewerZoom.Out));
        Add(Fit, 150, "Viewer_Fit", () => viewer().Zoom(ViewerZoom.Fit));
        Add(ActualSize, 160, "Viewer_ActualSize", () => viewer().Zoom(ViewerZoom.ActualSize));
        Add(MoveLeft, 170, "Command_ViewerMoveLeft", () => viewer().Zoom(ViewerZoom.MoveLeft));
        Add(MoveRight, 180, "Command_ViewerMoveRight", () => viewer().Zoom(ViewerZoom.MoveRight));
        Add(MoveUp, 190, "Command_ViewerMoveUp", () => viewer().Zoom(ViewerZoom.MoveUp));
        Add(MoveDown, 200, "Command_ViewerMoveDown", () => viewer().Zoom(ViewerZoom.MoveDown));
        Add(Metadata, 210, "Viewer_Metadata", () => viewer().ToggleMetadata());
        Add(Favorite, 220, "Command_ViewerFavorite", () => _ = viewer().ToggleFavoriteAsync());
        Add(OpenDefaultApp, 230, "Command_OpenInDefaultApp", () => _ = viewer().OpenInDefaultAppAsync());
        Add(OpenPlayer, 240, "Command_OpenInPlayer", () => _ = viewer().OpenInPlayerAsync());

        void Add(string id, int order, string label, Action execute) => registry.Add(
            new AppCommand(id, CommandGroups.ShortcutOnly, order, label, execute)
            {
                AppliesTo = () => regions.Viewer is not null,
                DynamicLabel = id == ToggleFullScreen ? FullScreenLabel : null,
            });
    }

    private string FullScreenLabel() =>
        localizer.Get(regions.IsViewerFullScreen ? "Viewer_FillWindow" : "Viewer_FullScreen");

    private async Task ToggleSlideshowAsync()
    {
        if (regions.Viewer is null)
        {
            await OpenFocusedAsync();
            if (regions.Viewer is not null)
            {
                await viewer().StartSlideshowAsync();
            }
        }
        else
        {
            await viewer().ToggleSlideshowAsync();
        }
    }

    private Task OpenFocusedAsync() => selection.FocusedId is { } id ? opener().ViewAsync(id) : Task.CompletedTask;
}
