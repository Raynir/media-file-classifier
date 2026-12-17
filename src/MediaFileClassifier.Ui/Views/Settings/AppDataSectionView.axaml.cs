using Avalonia;
using Avalonia.Controls;
using MediaFileClassifier.Ui.ViewModels.Settings;

namespace MediaFileClassifier.Ui.Views.Settings;

/// <summary>
/// Shows an <see cref="ViewModels.Settings.AppDataSectionViewModel"/>: the App data section of Settings &gt; General.
/// </summary>
public partial class AppDataSectionView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AppDataSectionView"/> class.
    /// </summary>
    public AppDataSectionView()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // Shown again (Settings reopened, or General selected again): the size may have changed since.
        (DataContext as AppDataSectionViewModel)?.Refresh();
    }
}
