using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.ViewModels.Settings;

/// <summary>
/// One entry in a settings category: a generated setting control or a custom section.
/// </summary>
public abstract class SettingsEntryViewModel : ViewModelBase
{
    private protected SettingsEntryViewModel(string category, string labelKey, Localizer localizer)
    {
        Category = category;
        LabelKey = labelKey;
        Localizer = localizer;
    }

    /// <summary>
    /// Gets the category, one of <c>SettingCategories</c>.
    /// </summary>
    public string Category { get; }

    /// <summary>
    /// Gets the label.
    /// </summary>
    public string Label => Localizer.Get(LabelKey);

    /// <summary>
    /// Gets the category's name, shown next to search results.
    /// </summary>
    public string CategoryLabel => Localizer.Get(SettingsCategoryViewModel.LabelKeyOf(Category));

    /// <summary>
    /// Gets or sets a value indicating whether the category's name is shown, as it is in search results.
    /// </summary>
    public bool ShowsCategory
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(ShowsGroupHeading));
                OnPropertyChanged(nameof(ShowsLabel));
            }
        }
    }

    /// <summary>
    /// Gets or sets the string key of the small heading above this entry, or <c>null</c>. Only the first entry of a
    /// group has one (MFC-1260).
    /// </summary>
    public string? GroupLabelKey { get; set; }

    /// <summary>
    /// Gets the small heading above this entry.
    /// </summary>
    public string? GroupHeading => GroupLabelKey is null ? null : Localizer.Get(GroupLabelKey);

    /// <summary>
    /// Gets a value indicating whether the group heading is shown. Search results have no headings.
    /// </summary>
    public bool ShowsGroupHeading => GroupLabelKey is not null && !ShowsCategory;

    /// <summary>
    /// Gets a value indicating whether the entry shows its own label: not when the heading above it says the same.
    /// </summary>
    public bool ShowsLabel => !(ShowsGroupHeading && GroupHeading == Label);

    /// <summary>
    /// Gets the string key of the label, which also identifies a hand-built section.
    /// </summary>
    public string LabelKey { get; }

    /// <summary>
    /// Gets the UI strings.
    /// </summary>
    private protected Localizer Localizer { get; }

    /// <summary>
    /// Checks whether the entry matches a search.
    /// </summary>
    /// <param name="search">The search text, trimmed and not empty.</param>
    /// <returns><c>true</c> if the label contains the text, ignoring case.</returns>
    public virtual bool Matches(string search) => Label.Contains(search, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>
    /// Updates the texts after a culture or pseudo-localisation switch.
    /// </summary>
    public virtual void RefreshTexts() => OnPropertyChanged(string.Empty);
}
