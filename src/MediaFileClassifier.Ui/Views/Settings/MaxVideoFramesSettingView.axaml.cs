using Avalonia.Controls;
using MediaFileClassifier.Ui.ViewModels.Settings;

namespace MediaFileClassifier.Ui.Views.Settings;

/// <summary>
/// "Most frames per video" of Settings › Processing (MFC-1246).
/// </summary>
public partial class MaxVideoFramesSettingView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MaxVideoFramesSettingView"/> class.
    /// </summary>
    public MaxVideoFramesSettingView()
    {
        InitializeComponent();

        // Analyses that ran while the page was away change the count.
        Loaded += (_, _) => _ = (DataContext as MaxVideoFramesSettingViewModel)?.RefreshMoreFramesAsync();
    }
}
