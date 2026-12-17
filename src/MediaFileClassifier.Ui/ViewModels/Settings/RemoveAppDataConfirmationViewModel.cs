using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.ViewModels.Settings;

/// <summary>
/// The confirmation before the app data is removed (MFC-865, D832): what is deleted, that libraries are not, and that
/// the app closes. Cancel is the default answer.
/// </summary>
public sealed partial class RemoveAppDataConfirmationViewModel : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RemoveAppDataConfirmationViewModel"/> class.
    /// </summary>
    /// <param name="size">The data folder's size, formatted, or a placeholder while it isn't known.</param>
    /// <param name="localizer">UI strings.</param>
    public RemoveAppDataConfirmationViewModel(string size, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);

        Message = localizer.Format("AppData_ConfirmMessage", size);
    }

    /// <summary>
    /// Raised when the user chose: <see langword="true"/> to remove and close, <see langword="false"/> to cancel.
    /// </summary>
    public event EventHandler<bool>? Answered;

    /// <summary>
    /// Gets the message, with the data folder's size.
    /// </summary>
    public string Message { get; }

    [RelayCommand]
    private void Remove() => Answered?.Invoke(this, true);

    [RelayCommand]
    private void Cancel() => Answered?.Invoke(this, false);
}
