using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;

namespace MediaFileClassifier.Ui.ViewModels.CustomFields;

/// <summary>
/// A question before something is deleted.
/// </summary>
public abstract partial class CustomFieldQuestionViewModel(string title) : ViewModelBase
{
    /// <summary>
    /// Raised with whether it was confirmed.
    /// </summary>
    public event EventHandler<bool>? Answered;

    /// <summary>
    /// Gets the question.
    /// </summary>
    public string Title { get; } = title;

    [RelayCommand]
    private void Confirm() => Answered?.Invoke(this, true);

    [RelayCommand]
    private void Cancel() => Answered?.Invoke(this, false);
}

/// <summary>
/// Whether to delete a field that has values.
/// </summary>
public sealed class DeleteFieldQuestionViewModel(string title, string valuesText, string undoText, string? searchesText = null) : CustomFieldQuestionViewModel(title)
{
    /// <summary>
    /// Gets how many items lose a value.
    /// </summary>
    public string ValuesText { get; } = valuesText;

    /// <summary>
    /// Gets which saved searches filter by the field, or <see langword="null"/> for none.
    /// </summary>
    public string? SearchesText { get; } = searchesText;

    /// <summary>
    /// Gets how long it can be undone.
    /// </summary>
    public string UndoText { get; } = undoText;
}

/// <summary>
/// A choice the items of a deleted one can change to.
/// </summary>
/// <param name="Id">The choice.</param>
/// <param name="Name">The name.</param>
public sealed record ReplacementChoice(Id<CustomFieldChoice> Id, string Name);

/// <summary>
/// Whether to delete a choice that items use, and what they get instead.
/// </summary>
public sealed partial class DeleteChoiceQuestionViewModel : CustomFieldQuestionViewModel
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DeleteChoiceQuestionViewModel"/> class.
    /// </summary>
    /// <param name="title">The question.</param>
    /// <param name="usedText">How many items use the choice.</param>
    /// <param name="replacements">The other choices.</param>
    public DeleteChoiceQuestionViewModel(string title, string usedText, IReadOnlyList<ReplacementChoice> replacements)
        : base(title)
    {
        UsedText = usedText;
        Replacements = replacements;
        Replacement = replacements.Count > 0 ? replacements[0] : null;
    }

    /// <summary>
    /// Gets how many items use the choice.
    /// </summary>
    public string UsedText { get; }

    /// <summary>
    /// Gets the other choices.
    /// </summary>
    public IReadOnlyList<ReplacementChoice> Replacements { get; }

    /// <summary>
    /// Gets a value indicating whether there is a choice to change to.
    /// </summary>
    public bool CanReplace => Replacements.Count > 0;

    /// <summary>
    /// Gets or sets a value indicating whether the items change to another choice.
    /// </summary>
    [ObservableProperty]
    public partial bool IsReplacing { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the items lose the choice.
    /// </summary>
    public bool IsRemoving
    {
        get => !IsReplacing;
        set => IsReplacing = !value;
    }

    /// <summary>
    /// Gets or sets the choice the items change to.
    /// </summary>
    [ObservableProperty]
    public partial ReplacementChoice? Replacement { get; set; }

    /// <summary>
    /// Gets the choice to send, or <see langword="null"/> to remove the value.
    /// </summary>
    public Id<CustomFieldChoice>? ReplacementId => IsReplacing ? Replacement?.Id : null;

    partial void OnIsReplacingChanged(bool value) => OnPropertyChanged(nameof(IsRemoving));
}
