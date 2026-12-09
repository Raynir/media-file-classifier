using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels;

namespace MediaFileClassifier.Ui.SavedSearches;

/// <summary>
/// Asks before a saved search is deleted (E09-S09-T02, D785). The focus starts on Cancel, and Esc cancels.
/// </summary>
public sealed partial class DeleteSavedSearchViewModel : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DeleteSavedSearchViewModel"/> class.
    /// </summary>
    /// <param name="name">The saved search's name.</param>
    /// <param name="localizer">UI strings.</param>
    public DeleteSavedSearchViewModel(string name, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        Question = localizer.Format("SavedSearch_DeletePrompt", name);
    }

    /// <summary>
    /// Raised once the user chose: <see langword="true"/> to delete.
    /// </summary>
    public event EventHandler<bool>? Answered;

    /// <summary>
    /// Gets the question.
    /// </summary>
    public string Question { get; }

    [RelayCommand]
    private void Delete() => Answered?.Invoke(this, true);

    [RelayCommand]
    private void Cancel() => Answered?.Invoke(this, false);
}
