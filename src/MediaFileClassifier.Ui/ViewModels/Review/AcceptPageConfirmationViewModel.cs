using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.ViewModels.Review;

/// <summary>
/// The confirmation of Accept all on this page (E08-S04-T02): always asked, with the count of items it accepts and the
/// offline ones it leaves out.
/// </summary>
public sealed partial class AcceptPageConfirmationViewModel : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AcceptPageConfirmationViewModel"/> class.
    /// </summary>
    /// <param name="count">The number of items that are accepted.</param>
    /// <param name="offline">The number of offline items that are left out.</param>
    /// <param name="localizer">UI strings.</param>
    public AcceptPageConfirmationViewModel(int count, int offline, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);

        Question = localizer.Format("ReviewGrid_AcceptQuestionPage", Format.Number(count));
        OfflineText = offline > 0 ? localizer.Format("ReviewGrid_OfflineLeftOut", Format.Number(offline)) : null;
        AcceptText = localizer.Format("ReviewGrid_AcceptCount", Format.Number(count));
    }

    /// <summary>
    /// Raised when the user chose: <see langword="true"/> to accept, <see langword="false"/> to cancel.
    /// </summary>
    public event EventHandler<bool>? Answered;

    /// <summary>
    /// Gets the question, with the number of items.
    /// </summary>
    public string Question { get; }

    /// <summary>
    /// Gets the "4 offline items are left out." line, or <see langword="null"/> when there are none.
    /// </summary>
    public string? OfflineText { get; }

    /// <summary>
    /// Gets the text of the Accept button, with the count.
    /// </summary>
    public string AcceptText { get; }

    [RelayCommand]
    private void Accept() => Answered?.Invoke(this, true);

    [RelayCommand]
    private void Cancel() => Answered?.Invoke(this, false);
}
