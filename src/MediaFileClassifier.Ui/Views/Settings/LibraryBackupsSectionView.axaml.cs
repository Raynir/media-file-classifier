using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MediaFileClassifier.Ui.ViewModels.Settings;

namespace MediaFileClassifier.Ui.Views.Settings;

/// <summary>
/// The backups inside the Settings "Library" page.
/// </summary>
public partial class LibraryBackupsSectionView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryBackupsSectionView"/> class.
    /// </summary>
    public LibraryBackupsSectionView()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is LibrarySectionViewModel section)
        {
            await SectionLifetime.AttachAsync(section);
        }
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        (DataContext as LibrarySectionViewModel)?.Detach();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnKeepLastLostFocus(object? sender, RoutedEventArgs e) => (DataContext as LibraryBackupsSectionViewModel)?.RestoreKeepLast();
}
