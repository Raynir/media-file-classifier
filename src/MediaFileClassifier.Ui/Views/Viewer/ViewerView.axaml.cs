using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.ViewModels.Viewer;
using MediaFileClassifier.Ui.Views.Details;

namespace MediaFileClassifier.Ui.Views.Viewer;

/// <summary>
/// Shows <see cref="ViewerViewModel"/>. What depends on the controls themselves is here: zoom, the pointer and focus
/// that keep the controls, and the narrow window's metadata panel.
/// </summary>
public sealed partial class ViewerView : UserControl, IDisposable
{
    private const double PanStep = 64;
    private const double NarrowWidth = 720;
    private const double PanelWidth = 360;

    private static readonly Animation Fade = new()
    {
        Duration = TimeSpan.FromMilliseconds(300),
        Children =
        {
            new KeyFrame { Cue = new Cue(0), Setters = { new Setter(OpacityProperty, 0d) } },
            new KeyFrame { Cue = new Cue(1), Setters = { new Setter(OpacityProperty, 1d) } },
        },
    };

    private ViewerViewModel? attached;
    private CancellationTokenSource? fading;
    private bool fadeNext;
    private Point lastPointer;
    private Window? window;

    /// <summary>
    /// Initializes a new instance of the <see cref="ViewerView"/> class.
    /// </summary>
    public ViewerView()
    {
        InitializeComponent();
        Picture.PropertyChanged += OnPicturePropertyChanged;
        ZoomOutButton.Click += (_, _) => Picture.Step(zoomIn: false);
        ZoomInButton.Click += (_, _) => Picture.Step(zoomIn: true);
        FitButton.Click += (_, _) => Picture.Fit();
        ActualButton.Click += (_, _) => Picture.ActualSize();
        AddHandler(PointerMovedEvent, OnAnyPointerMoved, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnAnyKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(GotFocusEvent, (_, _) => UpdateHold(), RoutingStrategies.Bubble, handledEventsToo: true);
        SizeChanged += (_, e) => MetadataPanel.Width = e.NewSize.Width < NarrowWidth ? e.NewSize.Width / 2 : PanelWidth;
        MoreInterval.ItemsSource = IntervalItems();
        MoreButton.Flyout!.Opened += (_, _) =>
        {
            MoreInterval.ItemsSource = IntervalItems();
            (DataContext as ViewerViewModel)?.RefreshPlayerMenu();
        };
        var intervals = (MenuFlyout)IntervalButton.Flyout!;
        intervals.Opening += (_, _) => intervals.ItemsSource = IntervalItems();
        intervals.Closed += (_, _) => UpdateHold();
        ShowZoom();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        CancelFade();
    }

    /// <inheritdoc/>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        window = TopLevel.GetTopLevel(this) as Window;
        if (window is not null)
        {
            window.PropertyChanged += OnWindowPropertyChanged;
        }
    }

    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (window is not null)
        {
            window.PropertyChanged -= OnWindowPropertyChanged;
            window = null;
        }
    }

    /// <inheritdoc/>
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        ReportScreen();
        Attach(DataContext as ViewerViewModel);

        // After the browser behind is hidden, which drops the focus it had.
        Dispatcher.UIThread.Post(() => Picture.Focus(), DispatcherPriority.Loaded);
    }

    /// <inheritdoc/>
    protected override void OnUnloaded(RoutedEventArgs e)
    {
        base.OnUnloaded(e);
        Attach(null);
        CancelFade();
    }

    private void Attach(ViewerViewModel? viewModel)
    {
        if (attached is not null)
        {
            attached.PropertyChanged -= OnViewModelChanged;
            attached.ZoomRequested -= OnZoomRequested;
        }

        attached = viewModel;
        if (viewModel is not null)
        {
            viewModel.PropertyChanged += OnViewModelChanged;
            viewModel.ZoomRequested += OnZoomRequested;
        }

        ShowControlsState();
        Stage.Classes.Set("slideshow", viewModel?.IsSlideshow == true);
        PauseSlideshowIfUnseen();
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty || e.Property == IsVisibleProperty)
        {
            PauseSlideshowIfUnseen();
        }
    }

    // Minimized or hidden to the tray, nobody sees the slideshow: it pauses, so the screen may turn off, and stays
    // paused when the window comes back.
    private void PauseSlideshowIfUnseen()
    {
        if (window is { WindowState: WindowState.Minimized } or { IsVisible: false })
        {
            attached?.PauseSlideshow();
        }
    }

    private async Task FadeInAsync()
    {
        CancelFade();
        var cancel = fading = new CancellationTokenSource();
        await Fade.RunAsync(Media, cancel.Token);
    }

    private void CancelFade()
    {
        fading?.Cancel();
        fading?.Dispose();
        fading = null;
    }

    private List<MenuItem> IntervalItems() =>
        [.. ViewerViewModel.Intervals.Select(seconds =>
        {
            var item = new MenuItem
            {
                Header = attached is null ? seconds.ToString(CultureInfo.CurrentCulture) : attached.IntervalName(seconds),
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = attached?.IntervalSeconds == seconds,
            };
            item.Click += (_, _) => attached?.SetInterval(seconds);
            return item;
        })];

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewerViewModel.Item))
        {
            // Zoom goes back to Fit for each item.
            Picture.Fit();
            fadeNext = attached is { IsSlideshow: true, Fades: true, Item: not null };
        }
        else if (e.PropertyName == nameof(ViewerViewModel.PreviewBitmap))
        {
            // When the new item's picture is there, not while the old one goes.
            if (fadeNext && attached?.PreviewBitmap is not null)
            {
                fadeNext = false;
                _ = FadeInAsync();
            }
        }
        else if (e.PropertyName == nameof(ViewerViewModel.IsSlideshow))
        {
            Stage.Classes.Set("slideshow", attached?.IsSlideshow == true);

            // It can start after the window went, while the results were still being read.
            PauseSlideshowIfUnseen();
        }
        else if (e.PropertyName == nameof(ViewerViewModel.ControlsVisible))
        {
            ShowControlsState();
        }
    }

    // Without the controls there's no pointer either.
    private void ShowControlsState()
    {
        var shown = attached?.ControlsVisible ?? true;
        Stage.Classes.Set("quiet", !shown);
        Stage.Cursor = shown ? Cursor.Default : new Cursor(StandardCursorType.None);

        // Hidden controls can't keep the focus.
        if (!shown && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused
            && this.IsVisualAncestorOf(focused) && !MetadataPanel.IsKeyboardFocusWithin)
        {
            Picture.Focus();
        }
    }

    private void OnZoomRequested(object? sender, ViewerZoom zoom)
    {
        switch (zoom)
        {
            case ViewerZoom.In:
                Picture.Step(zoomIn: true);
                break;
            case ViewerZoom.Out:
                Picture.Step(zoomIn: false);
                break;
            case ViewerZoom.Fit:
                Picture.Fit();
                break;
            case ViewerZoom.ActualSize:
                Picture.ActualSize();
                break;
            case ViewerZoom.MoveLeft:
                Picture.Pan(new Vector(PanStep, 0));
                break;
            case ViewerZoom.MoveRight:
                Picture.Pan(new Vector(-PanStep, 0));
                break;
            case ViewerZoom.MoveUp:
                Picture.Pan(new Vector(0, PanStep));
                break;
            default:
                Picture.Pan(new Vector(0, -PanStep));
                break;
        }
    }

    private void OnAnyPointerMoved(object? sender, PointerEventArgs e)
    {
        // Layout changes under a still pointer also report a move.
        var position = e.GetPosition(this);
        if (position == lastPointer)
        {
            return;
        }

        lastPointer = position;
        UpdateHold(e.Source as Visual);
        attached?.ShowControls();
    }

    private void OnAnyKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab)
        {
            attached?.ShowControls();
        }
    }

    // The controls stay while the pointer is over one or one has the keyboard focus, or the More menu is open.
    private void UpdateHold(Visual? under = null)
    {
        if (attached is null)
        {
            return;
        }

        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        attached.HoldControls = MoreButton.Flyout?.IsOpen == true
            || IntervalButton.Flyout?.IsOpen == true
            || SlideshowBar.IsPointerOver
            || IsControl(under)
            || TopBar.IsPointerOver || BottomBar.IsPointerOver || PreviousButton.IsPointerOver || NextButton.IsPointerOver
            || (focused is Button && focused.Classes.Contains(":focus-visible") && IsControl(focused));
    }

    private bool IsControl(Visual? visual) =>
        visual is not null && visual.GetSelfAndVisualAncestors().Any(
            part => part is Button || ReferenceEquals(part, TopBar) || ReferenceEquals(part, SlideshowBar) || ReferenceEquals(part, BottomBar) || part.Classes.Contains("PlayerBar"));

    private void ShowZoom() => ZoomText.Text = Picture.Zoom.ToString("P0", CultureInfo.CurrentCulture);

    private void OnPicturePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ZoomImage.ZoomProperty)
        {
            ShowZoom();
            if (DataContext is ViewerViewModel viewModel)
            {
                if (!Picture.IsFit)
                {
                    viewModel.PauseSlideshow();
                }

                _ = viewModel.OnZoomChangedAsync(Picture.Zoom);
            }
        }
    }

    private void ReportScreen()
    {
        if (DataContext is ViewerViewModel viewModel && TopLevel.GetTopLevel(this)?.Screens?.ScreenFromVisual(this) is { } screen)
        {
            viewModel.ScreenPixels = new PixelSize(screen.Bounds.Width, screen.Bounds.Height);
        }
    }
}
