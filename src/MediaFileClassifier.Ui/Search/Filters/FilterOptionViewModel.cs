using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels;

namespace MediaFileClassifier.Ui.Search.Filters;

/// <summary>
/// One check box of a multi-select filter (E10-S02-T01).
/// </summary>
public sealed partial class FilterOptionViewModel : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FilterOptionViewModel"/> class.
    /// </summary>
    /// <param name="value">The value stored in the filter.</param>
    /// <param name="text">The text shown.</param>
    /// <param name="localizer">The localized texts.</param>
    /// <param name="depth">How deep it sits in a tree of options (E11-S04), 0 for the top level.</param>
    /// <param name="hasChildren">Whether it has sub-options, so it offers the + subs toggle.</param>
    /// <param name="label">What the accessible name says instead of the text, or <see langword="null"/>.</param>
    public FilterOptionViewModel(string value, string text, Localizer localizer, int depth = 0, bool hasChildren = false, string? label = null)
    {
        Value = value;
        Text = text;
        Label = label ?? text;
        Depth = depth;
        HasChildren = hasChildren;
        Facet = new FacetCountViewModel(localizer);
        Facet.PropertyChanged += (_, _) => OnPropertyChanged(nameof(AccessibleName));
    }

    /// <summary>
    /// Gets the value stored in the filter.
    /// </summary>
    public string Value { get; }

    /// <summary>
    /// Gets the text shown.
    /// </summary>
    public string Text { get; }

    /// <summary>
    /// Gets the count at the end of the row (E10-S06).
    /// </summary>
    public FacetCountViewModel Facet { get; }

    /// <summary>
    /// Gets the accessible name of the check box: the text and the count.
    /// </summary>
    public string AccessibleName => Facet.Name(Label);

    private string Label { get; }

    /// <summary>
    /// Gets how deep the option sits in a tree of options (E11-S04), 0 for the top level.
    /// </summary>
    public int Depth { get; }

    /// <summary>
    /// Gets a value indicating whether the option has sub-options, so it can include them.
    /// </summary>
    public bool HasChildren { get; }

    /// <summary>
    /// Gets the indent of the row.
    /// </summary>
    public Avalonia.Thickness Indent => new(Depth * 16, 0, 0, 0);

    /// <summary>
    /// Gets or sets a value indicating whether a ticked option includes its sub-options too (the + subs toggle, E11-S04). On
    /// by default.
    /// </summary>
    [ObservableProperty]
    public partial bool IncludeSubOptions { get; set; } = true;

    /// <summary>
    /// Gets a value indicating whether the + subs toggle shows: for an option with sub-options.
    /// </summary>
    public bool OffersSubOptions => HasChildren;

    /// <summary>
    /// Gets or sets a value indicating whether the option is ticked.
    /// </summary>
    [ObservableProperty]
    public partial bool IsChecked { get; set; }
}
