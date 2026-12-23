using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using MediaFileClassifier.Ui.ViewModels.Import;

namespace MediaFileClassifier.Ui.Views.Import;

/// <summary>
/// The Undo dialog of a metadata import (E07-S09 section 8).
/// </summary>
public partial class UndoImportView : UserControl
{
    private UndoImportViewModel? watched;

    /// <summary>Initializes a new instance of the <see cref="UndoImportView"/> class.</summary>
    public UndoImportView()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (watched is not null)
        {
            watched.PropertyChanged -= OnChanged;
        }

        watched = DataContext as UndoImportViewModel;
        if (watched is not null)
        {
            watched.PropertyChanged += OnChanged;
            FocusLater();
        }
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UndoImportViewModel.State))
        {
            FocusLater();
        }
    }

    // Cancel when changes would be lost, else the button that goes on.
    private void FocusLater() => Dispatcher.UIThread.Post(
        () =>
        {
            Button target = watched switch
            {
                { IsClean: true } => UndoButton,
                { IsFailed: true } => CloseButton,
                _ => CancelButton,
            };
            target.Focus(Avalonia.Input.NavigationMethod.Tab);
        },
        DispatcherPriority.Background);
}
