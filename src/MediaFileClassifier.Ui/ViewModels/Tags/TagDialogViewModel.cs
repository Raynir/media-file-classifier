using CommunityToolkit.Mvvm.Input;

namespace MediaFileClassifier.Ui.ViewModels.Tags;

/// <summary>
/// A dialog of the Tags page: a title, Cancel and one main button.
/// </summary>
/// <param name="title">The title.</param>
public abstract partial class TagDialogViewModel(string title) : ViewModelBase
{
    /// <summary>Raised with <see langword="true"/> for the main button and <see langword="false"/> for Cancel.</summary>
    public event EventHandler<bool>? Answered;

    /// <summary>Gets the title.</summary>
    public string Title { get; } = title;

    /// <summary>Gets a value indicating whether the main button can be used.</summary>
    protected virtual bool CanConfirm => true;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => Answered?.Invoke(this, true);

    [RelayCommand]
    private void Cancel() => Answered?.Invoke(this, false);
}
