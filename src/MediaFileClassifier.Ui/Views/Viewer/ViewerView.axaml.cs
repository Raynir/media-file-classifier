using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MediaFileClassifier.Ui.ViewModels.Viewer;
using MediaFileClassifier.Ui.Views.Details;

namespace MediaFileClassifier.Ui.Views.Viewer;

/// <summary>
/// The full-screen viewer (E14-S08). It tells the view model the screen's size, loads the full resolution when the zoom
/// needs it, and takes the keyboard.
/// </summary>
public partial class ViewerView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ViewerView"/> class.
    /// </summary>
    public ViewerView()
    {
        InitializeComponent();
        Picture.PropertyChanged += OnPicturePropertyChanged;
    }

    /// <inheritdoc />
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        ReportScreen();

        // After the browser behind is hidden, which drops the focus it had.
        Dispatcher.UIThread.Post(() => Picture.Focus(), DispatcherPriority.Loaded);
    }

    private void OnPicturePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ZoomImage.ZoomProperty && DataContext is ViewerViewModel viewModel)
        {
            _ = viewModel.OnZoomChangedAsync(Picture.Zoom);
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
