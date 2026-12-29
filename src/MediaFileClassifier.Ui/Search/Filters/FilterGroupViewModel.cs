using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels;

namespace MediaFileClassifier.Ui.Search.Filters;

/// <summary>
/// A collapsible group of the Filters flyout (D1193).
/// </summary>
public sealed partial class FilterGroupViewModel : ViewModelBase
{
    private readonly Localizer localizer;
    private readonly Action<FilterGroupViewModel> expandedChanged;

    /// <summary>
    /// Initializes a new instance of the <see cref="FilterGroupViewModel"/> class.
    /// </summary>
    /// <param name="group">The group.</param>
    /// <param name="editors">The controls of its filters, in order.</param>
    /// <param name="localizer">The localizer.</param>
    /// <param name="isExpanded">Whether it starts open.</param>
    /// <param name="expandedChanged">Called when it is opened or closed.</param>
    public FilterGroupViewModel(
        FilterGroup group,
        IReadOnlyList<FilterEditorViewModel> editors,
        Localizer localizer,
        bool isExpanded,
        Action<FilterGroupViewModel> expandedChanged)
    {
        this.localizer = localizer;
        this.expandedChanged = expandedChanged;
        Group = group;
        Editors = editors;
        Title = localizer.Get("Filter_Group_" + group);
        IsExpanded = isExpanded;
    }

    /// <summary>
    /// Gets the group.
    /// </summary>
    public FilterGroup Group { get; }

    /// <summary>
    /// Gets the heading.
    /// </summary>
    public string Title { get; }

    /// <summary>
    /// Gets the controls of the group's filters.
    /// </summary>
    public IReadOnlyList<FilterEditorViewModel> Editors { get; }

    /// <summary>
    /// Gets or sets a value indicating whether the group is open.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    public partial bool IsExpanded { get; set; }

    /// <summary>
    /// Gets how many of the group's filters are set.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSet), nameof(AccessibleName))]
    public partial int SetCount { get; set; }

    /// <summary>
    /// Gets a value indicating whether any of its filters is set.
    /// </summary>
    public bool HasSet => SetCount > 0;

    /// <summary>
    /// Gets the heading's accessible name, such as "Media, 2 filters set, expanded".
    /// </summary>
    public string AccessibleName => localizer.Format(
        (IsExpanded ? "Filter_GroupExpandedName" : "Filter_GroupCollapsedName") + (SetCount == 1 ? "_One" : string.Empty),
        Title,
        SetCount);

    partial void OnIsExpandedChanged(bool value) => expandedChanged(this);
}
