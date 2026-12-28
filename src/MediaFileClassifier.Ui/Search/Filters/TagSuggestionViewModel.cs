using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels;

namespace MediaFileClassifier.Ui.Search.Filters;

/// <summary>
/// One tag offered in the tag filter as the user types, with its count (E10-S06).
/// </summary>
public sealed class TagSuggestionViewModel : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TagSuggestionViewModel"/> class.
    /// </summary>
    /// <param name="name">The tag.</param>
    /// <param name="localizer">The localized texts.</param>
    public TagSuggestionViewModel(string name, Localizer localizer)
    {
        Name = name;
        Facet = new FacetCountViewModel(localizer);
        Facet.PropertyChanged += (_, _) => OnPropertyChanged(nameof(AccessibleName));
    }

    /// <summary>
    /// Gets the tag.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the count at the end of the row.
    /// </summary>
    public FacetCountViewModel Facet { get; }

    /// <summary>
    /// Gets the accessible name: the tag and the count.
    /// </summary>
    public string AccessibleName => Facet.Name(Name);
}
