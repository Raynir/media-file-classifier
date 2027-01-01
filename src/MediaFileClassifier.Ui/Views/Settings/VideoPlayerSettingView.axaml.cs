using Avalonia;
using Avalonia.Controls;
using MediaFileClassifier.Ui.ViewModels.Settings;

namespace MediaFileClassifier.Ui.Views.Settings;

/// <summary>
/// The "Video player" setting (E14-S10).
/// </summary>
public partial class VideoPlayerSettingView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="VideoPlayerSettingView"/> class.
    /// </summary>
    public VideoPlayerSettingView()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as VideoPlayerSettingViewModel)?.Refresh();
    }
}
