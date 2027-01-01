using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Shortcuts;
using MediaFileClassifier.Ui.ViewModels;

namespace MediaFileClassifier.Ui.Views;

/// <summary>
/// The main application window. Restores and saves its placement for the current monitor setup through
/// <see cref="LayoutStore"/> (E13-S01-T03).
/// </summary>
public partial class MainWindow : Window
{
    private readonly LayoutStore? layoutStore;
    private readonly Size defaultSize;
    private PixelPoint normalPosition;
    private Size normalSize;
    private bool isPlacementRestored;
    private ShellRegions? regions;
    private WindowState stateBeforeFullScreen;
    private bool isFullScreen;

    /// <summary>
    /// Initializes a new instance of the <see cref="MainWindow"/> class. Used by the XAML designer only.
    /// </summary>
    public MainWindow()
    {
        InitializeComponent();
        defaultSize = new Size(Width, Height);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="MainWindow"/> class.
    /// </summary>
    /// <param name="layoutStore">Saves and restores the layout.</param>
    /// <param name="shortcuts">Runs commands from the keymap's shortcuts (E16-S01).</param>
    /// <param name="quitGuard">Asks before closing while work is pending, and stops the jobs (D027).</param>
    public MainWindow(LayoutStore layoutStore, ShortcutHandler shortcuts, QuitGuard quitGuard)
        : this()
    {
        this.layoutStore = layoutStore;
        shortcuts.Attach(this);

        RestorePlacement(layoutStore.PlacementFor(CurrentMonitorSetup()));
        PositionChanged += (_, _) => RememberPlacement();
        SizeChanged += (_, _) => RememberPlacement();
        Opened += (_, _) => OnOpened();
        Closing += (_, _) =>
        {
            RememberPlacement();
            layoutStore.Flush();
        };
        quitGuard.Attach(this);
        DataContextChanged += (_, _) => FollowViewer();
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty)
        {
            RememberPlacement();
        }
    }

    // The full-screen viewer asks for the whole screen (E14-S08); leaving puts the window back as it was.
    private void FollowViewer()
    {
        if (regions is not null)
        {
            regions.PropertyChanged -= OnRegionsChanged;
        }

        regions = (DataContext as MainWindowViewModel)?.Regions;
        if (regions is not null)
        {
            regions.PropertyChanged += OnRegionsChanged;
        }
    }

    private void OnRegionsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellRegions.IsViewerFullScreen))
        {
            SetFullScreen(regions!.IsViewerFullScreen);
        }
    }

    private void SetFullScreen(bool fullScreen)
    {
        if (fullScreen == isFullScreen)
        {
            return;
        }

        if (fullScreen)
        {
            stateBeforeFullScreen = WindowState;
            isFullScreen = true;
            WindowState = WindowState.FullScreen;
            return;
        }

        // Still set while the state changes, so the screen-sized bounds are never remembered as the window's own.
        var position = normalPosition;
        var size = normalSize;
        WindowState = stateBeforeFullScreen;
        if (stateBeforeFullScreen == WindowState.Normal)
        {
            Position = position;
            Width = size.Width;
            Height = size.Height;
        }

        isFullScreen = false;
        RememberPlacement();
    }

    private void RestorePlacement(WindowPlacement? placement)
    {
        if (placement is null)
        {
            return;
        }

        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = new PixelPoint(placement.X, placement.Y);
        Width = placement.Width;
        Height = placement.Height;
        normalPosition = Position;
        normalSize = new Size(Width, Height);
        if (placement.IsMaximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private void OnOpened()
    {
        if (WindowState == WindowState.Normal)
        {
            normalPosition = Position;
            normalSize = new Size(Width, Height);
        }

        KeepOnScreen();
        isPlacementRestored = true;
        RememberPlacement();
    }

    // A saved position can be off-screen after a monitor was disconnected: fall back to the default placement.
    private void KeepOnScreen()
    {
        var placement = CurrentPlacement();
        if (Screens.Primary is not { } primary || MonitorSetup.IsReachable(placement, primary.Scaling, Screens.All.Select(screen => screen.WorkingArea)))
        {
            return;
        }

        var size = new Size(
            Math.Min(defaultSize.Width, primary.WorkingArea.Width / primary.Scaling),
            Math.Min(defaultSize.Height, primary.WorkingArea.Height / primary.Scaling));
        Width = size.Width;
        Height = size.Height;
        Position = primary.WorkingArea.CenterRect(PixelRect.FromRect(new Rect(size), primary.Scaling)).Position;
        normalPosition = Position;
        normalSize = size;
    }

    private void RememberPlacement()
    {
        if (layoutStore is null || !isPlacementRestored || isFullScreen)
        {
            return;
        }

        if (WindowState == WindowState.Normal)
        {
            normalPosition = Position;
            normalSize = new Size(Width, Height);
        }

        layoutStore.RememberPlacement(CurrentMonitorSetup(), CurrentPlacement());
    }

    private WindowPlacement CurrentPlacement() => new(
        normalPosition.X,
        normalPosition.Y,
        normalSize.Width,
        normalSize.Height,
        WindowState == WindowState.Maximized);

    private string CurrentMonitorSetup() => MonitorSetup.Fingerprint(Screens.All.Select(screen => (screen.Bounds, screen.Scaling)));
}
