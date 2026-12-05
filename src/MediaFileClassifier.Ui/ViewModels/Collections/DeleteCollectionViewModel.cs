using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.ViewModels.Collections;

/// <summary>
/// The confirmation before a collection is deleted (E11-S02-T02): it always asks, and says the items stay in the library.
/// </summary>
public sealed partial class DeleteCollectionViewModel : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DeleteCollectionViewModel"/> class.
    /// </summary>
    /// <param name="name">The collection's name.</param>
    /// <param name="itemCount">How many items it has.</param>
    /// <param name="localizer">UI strings.</param>
    public DeleteCollectionViewModel(string name, int itemCount, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);

        Question = localizer.Format("CollectionDelete_Question", name);
        Explanation = itemCount switch
        {
            0 => localizer["CollectionDelete_ExplanationEmpty"],
            1 => localizer["CollectionDelete_ExplanationOne"],
            _ => localizer.Format("CollectionDelete_Explanation", Format.Number(itemCount)),
        };
    }

    /// <summary>
    /// Raised when the user chose: <see langword="true"/> to delete.
    /// </summary>
    public event EventHandler<bool>? Answered;

    /// <summary>
    /// Gets the question, with the name.
    /// </summary>
    public string Question { get; }

    /// <summary>
    /// Gets what happens to the items.
    /// </summary>
    public string Explanation { get; }

    [RelayCommand]
    private void Delete() => Answered?.Invoke(this, true);

    [RelayCommand]
    private void Cancel() => Answered?.Invoke(this, false);
}
