using Avalonia.Controls;
using Avalonia.Input;
using MediaFileClassifier.Ui.ViewModels.CustomFields;

namespace MediaFileClassifier.Ui.Views.CustomFields;

/// <summary>
/// The custom fields dialog on the desktop (MFC-512). Closing asks about unsaved changes first.
/// </summary>
public partial class CustomFieldsWindow : Window
{
    private bool mayClose;
    private bool isAsking;

    /// <summary>
    /// Initializes a new instance of the <see cref="CustomFieldsWindow"/> class.
    /// </summary>
    public CustomFieldsWindow()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnClosing(e);

        // The application closing isn't held up: there is nothing to ask once it goes.
        if (!e.Cancel && !mayClose && e.CloseReason is WindowCloseReason.WindowClosing or WindowCloseReason.Undefined && DataContext is CustomFieldsViewModel viewModel)
        {
            e.Cancel = true;
            _ = CloseWhenAllowedAsync(viewModel);
        }
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private async Task CloseWhenAllowedAsync(CustomFieldsViewModel viewModel)
    {
        if (isAsking)
        {
            return;
        }

        isAsking = true;
        try
        {
            if (await viewModel.CanCloseAsync())
            {
                mayClose = true;
                Close();
            }
        }
        finally
        {
            isAsking = false;
        }
    }
}
