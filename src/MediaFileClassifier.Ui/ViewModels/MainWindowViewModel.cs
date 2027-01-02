using MediaFileClassifier.Ui.Commands.Palette;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Shortcuts;
using MediaFileClassifier.Ui.StatusBar;

namespace MediaFileClassifier.Ui.ViewModels;

/// <summary>
/// View model of the main window (E13-S01). Navigation is view-model-first: features fill the areas through
/// <see cref="Regions"/>, and the window shows the views that <see cref="ViewLocator"/> maps to them.
/// </summary>
public sealed class MainWindowViewModel : ViewModelBase
{
    /// <summary>
    /// Gets the library switcher above the navigation tree (E02-S08), or <see langword="null"/> where there's none.
    /// </summary>
    public Libraries.LibrarySwitcherViewModel? Switcher { get; }

    /// <summary>
    /// Gets a value indicating whether a library is opening: the menus, tree, toolbar and details are disabled.
    /// </summary>
    public bool IsSwitching => Switcher?.IsOpening == true;

    /// <summary>
    /// Initializes a new instance of the <see cref="MainWindowViewModel"/> class.
    /// </summary>
    /// <param name="layout">Which panels are shown, and how wide.</param>
    /// <param name="regions">What the areas show.</param>
    /// <param name="commands">The command registry, for binding buttons and menus by command ID.</param>
    /// <param name="menu">The main menu.</param>
    /// <param name="statusBar">The status bar.</param>
    /// <param name="modelBanner">The "no model" banner.</param>
    /// <param name="toasts">The toasts in the corner of the window.</param>
    /// <param name="drops">Drag-and-drop import (E03-S06), or <c>null</c> where dropping isn't supported.</param>
    /// <param name="crashReport">The "didn't close properly" card (E19-S08), or <c>null</c> for none.</param>
    /// <param name="update">The update card (E19-S05), or <c>null</c> for none.</param>
    /// <param name="switcher">The library switcher, or <see langword="null"/> where there's none.</param>
    /// <param name="notificationPanel">The notification panel, or <see langword="null"/> for none.</param>
    /// <param name="shortcuts">The shortcut reference. Taking it also builds the keymap, which gives the
    /// commands their shortcuts.</param>
    /// <param name="about">The About overlay (MFC-1023).</param>
    /// <param name="palette">The command palette (E13-S09).</param>
    public MainWindowViewModel(
        ShellLayout layout,
        ShellRegions regions,
        CommandRegistry commands,
        MainMenuViewModel menu,
        StatusBarViewModel statusBar,
        ShortcutReferenceViewModel shortcuts,
        About.AboutViewModel about,
        Models.ModelBannerViewModel modelBanner,
        Notifications.ToastHostViewModel toasts,
        Libraries.DropImportViewModel? drops = null,
        Diagnostics.CrashReportViewModel? crashReport = null,
        Updates.UpdateViewModel? update = null,
        Libraries.LibrarySwitcherViewModel? switcher = null,
        Notifications.NotificationPanelViewModel? notificationPanel = null,
        CommandPaletteViewModel? palette = null)
    {
        Palette = palette;
        if (palette is not null)
        {
            // Not over a card or the full-screen viewer (D1354 design, E14-S08).
            palette.CanOpen = () => Regions!.Viewer is null && CrashReport?.IsOpen != true && Update?.IsOpen != true
                && !About!.State.IsOpen && !Shortcuts!.State.IsOpen;
        }

        NotificationPanel = notificationPanel;
        Switcher = switcher;
        if (switcher is not null)
        {
            switcher.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(Libraries.LibrarySwitcherViewModel.IsOpening))
                {
                    OnPropertyChanged(nameof(IsSwitching));
                }
            };
        }

        Update = update;
        CrashReport = crashReport;
        Drops = drops;
        About = about;
        Toasts = toasts;
        ModelBanner = modelBanner;
        Layout = layout;
        Regions = regions;
        Commands = commands;
        Menu = menu;
        StatusBar = statusBar;
        Shortcuts = shortcuts;
        // A drawer over a panel that the page doesn't show would leave only its scrim (D1476): close it, whether the
        // page changes under an open drawer or a command opens one during setup.
        regions.PropertyChanged += (_, e) =>
        {
            if ((e.PropertyName == nameof(ShellRegions.IsSetup) && regions.IsSetup)
                || (e.PropertyName == nameof(ShellRegions.HasDetails) && !regions.HasDetails && layout.Details.IsDrawerOpen))
            {
                layout.CloseDrawers();
            }
        };
        layout.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellLayout.IsAnyDrawerOpen) && layout.IsAnyDrawerOpen && regions.IsSetup)
            {
                layout.CloseDrawers();
            }
        };

        NavigationContextMenu =
        [
            commands[ShellCommands.CollapseNavigation],
            commands[ShellCommands.ToggleNavigation],
            new MenuSeparator(),
            commands[ShellCommands.ResetLayout],
        ];
        DetailsContextMenu =
        [
            commands[ShellCommands.CollapseDetails],
            commands[ShellCommands.ToggleDetails],
            new MenuSeparator(),
            commands[ShellCommands.ResetLayout],
        ];
        StatusBarContextMenu = [commands[ShellCommands.ToggleStatusBar]];
    }

    /// <summary>
    /// Gets the "no model" banner (E06-S12-T04).
    /// </summary>
    public Models.ModelBannerViewModel ModelBanner { get; }

    /// <summary>
    /// Gets which panels are shown, and how wide.
    /// </summary>
    public ShellLayout Layout { get; }

    /// <summary>
    /// Gets what the navigation, toolbar, media browser and details areas show.
    /// </summary>
    public ShellRegions Regions { get; }

    /// <summary>
    /// Gets the command registry. Bind a surface with <c>{Binding Commands[view.toggle-navigation]}</c>.
    /// </summary>
    public CommandRegistry Commands { get; }

    /// <summary>
    /// Gets the main menu.
    /// </summary>
    public MainMenuViewModel Menu { get; }

    /// <summary>
    /// Gets the status bar.
    /// </summary>
    public StatusBarViewModel StatusBar { get; }

    /// <summary>
    /// Gets drag-and-drop import (E03-S06), or <c>null</c> where dropping isn't supported.
    /// </summary>
    public Libraries.DropImportViewModel? Drops { get; }

    /// <summary>
    /// Gets the toasts (E15-S01).
    /// </summary>
    public Notifications.ToastHostViewModel Toasts { get; }

    /// <summary>
    /// Gets the notification panel, or <see langword="null"/> without one.
    /// </summary>
    public Notifications.NotificationPanelViewModel? NotificationPanel { get; }

    /// <summary>
    /// Gets the shortcut reference overlay.
    /// </summary>
    public ShortcutReferenceViewModel Shortcuts { get; }

    /// <summary>
    /// Gets the command palette (E13-S09), or <see langword="null"/>.
    /// </summary>
    public CommandPaletteViewModel? Palette { get; }

    /// <summary>
    /// Gets the About overlay (MFC-1023).
    /// </summary>
    public About.AboutViewModel About { get; }

    /// <summary>
    /// Gets the "didn't close properly" card (E19-S08), or <c>null</c> for none.
    /// </summary>
    public Diagnostics.CrashReportViewModel? CrashReport { get; }

    /// <summary>
    /// Gets the update card (E19-S05), or <see langword="null"/> where there's none.
    /// </summary>
    public Updates.UpdateViewModel? Update { get; }

    /// <summary>
    /// Gets the entries of the navigation panel's context menu.
    /// </summary>
    public IReadOnlyList<IMenuEntry> NavigationContextMenu { get; }

    /// <summary>
    /// Gets the entries of the details panel's context menu.
    /// </summary>
    public IReadOnlyList<IMenuEntry> DetailsContextMenu { get; }

    /// <summary>
    /// Gets the entries of the status bar's context menu.
    /// </summary>
    public IReadOnlyList<IMenuEntry> StatusBarContextMenu { get; }
}
