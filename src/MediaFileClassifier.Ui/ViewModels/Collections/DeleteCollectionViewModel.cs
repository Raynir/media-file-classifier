using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.ViewModels.Collections;

/// <summary>
/// The confirmation before a collection is deleted (E11-S02-T02): it always asks, and says the items stay in the library.
/// A collection with sub-collections also asks what happens to them (E11-S04-T04, D709): move up, the default, or delete.
/// </summary>
public sealed partial class DeleteCollectionViewModel : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DeleteCollectionViewModel"/> class.
    /// </summary>
    /// <param name="name">The collection's name.</param>
    /// <param name="itemCount">How many items it has.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="subCollections">How many direct sub-collections it has.</param>
    /// <param name="allSubCollections">How many sub-collections it has at every depth.</param>
    public DeleteCollectionViewModel(string name, int itemCount, Localizer localizer, int subCollections = 0, int allSubCollections = 0)
    {
        ArgumentNullException.ThrowIfNull(localizer);

        Question = localizer.Format("CollectionDelete_Question", name);
        HasSubCollections = subCollections > 0;
        if (HasSubCollections)
        {
            var deep = Math.Max(allSubCollections, subCollections);
            Explanation = deep == 1
                ? localizer["CollectionDelete_SubOne"]
                : deep == subCollections
                    ? localizer.Format("CollectionDelete_Sub", Format.Number(subCollections))
                    : localizer.Format("CollectionDelete_SubDeep", Format.Number(subCollections), Format.Number(deep));
            ItemsNote = localizer["CollectionDelete_ItemsStay"];
            return;
        }

        Explanation = itemCount switch
        {
            0 => localizer["CollectionDelete_ExplanationEmpty"],
            1 => localizer["CollectionDelete_ExplanationOne"],
            _ => localizer.Format("CollectionDelete_Explanation", Format.Number(itemCount)),
        };
        ItemsNote = string.Empty;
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
    /// Gets what happens to the items, or for a parent what the choice is about.
    /// </summary>
    public string Explanation { get; }

    /// <summary>
    /// Gets a value indicating whether the collection has sub-collections, so the dialog asks what happens to them.
    /// </summary>
    public bool HasSubCollections { get; }

    /// <summary>
    /// Gets the note that items are never deleted, shown below the choice; empty without sub-collections.
    /// </summary>
    public string ItemsNote { get; }

    /// <summary>
    /// Gets or sets a value indicating whether the sub-collections are deleted too; by default they move up one level.
    /// </summary>
    [ObservableProperty]
    public partial bool DeleteSubCollections { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the sub-collections move up one level (the default); the other radio button.
    /// </summary>
    public bool MoveUp
    {
        get => !DeleteSubCollections;
        set
        {
            if (value)
            {
                DeleteSubCollections = false;
            }
        }
    }

    partial void OnDeleteSubCollectionsChanged(bool value) => OnPropertyChanged(nameof(MoveUp));

    [RelayCommand]
    private void Delete() => Answered?.Invoke(this, true);

    [RelayCommand]
    private void Cancel() => Answered?.Invoke(this, false);
}
