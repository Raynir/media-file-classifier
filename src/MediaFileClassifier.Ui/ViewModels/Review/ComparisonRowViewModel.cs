using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Domain.Metadata;

namespace MediaFileClassifier.Ui.ViewModels.Review;

/// <summary>
/// A row of the re-analysis comparison (E08-S06-T01): a field, or the tags, with the previous run's value, the new
/// run's value and the user value. A field row that needs a decision offers its resolutions as a radio group, with
/// nothing preselected (E08-S06-T02).
/// </summary>
public sealed partial class ComparisonRowViewModel : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ComparisonRowViewModel"/> class.
    /// </summary>
    /// <param name="label">The field's name.</param>
    /// <param name="isChanged">Whether the row needs a decision.</param>
    /// <param name="previous">The previous run's cell.</param>
    /// <param name="next">The new run's cell.</param>
    /// <param name="user">The user value's cell.</param>
    public ComparisonRowViewModel(string label, bool isChanged, ComparisonCell previous, ComparisonCell next, ComparisonCell user)
    {
        Label = label;
        IsChanged = isChanged;
        Previous = previous;
        New = next;
        User = user;
    }

    /// <summary>
    /// Gets the field's name.
    /// </summary>
    public string Label { get; }

    /// <summary>
    /// Gets a value indicating whether the runs differ or the user value has a suggestion: the row is tinted and
    /// listed, not collapsed.
    /// </summary>
    public bool IsChanged { get; }

    /// <summary>
    /// Gets the previous run's value.
    /// </summary>
    public ComparisonCell Previous { get; }

    /// <summary>
    /// Gets the new run's value.
    /// </summary>
    public ComparisonCell New { get; }

    /// <summary>
    /// Gets the user value, or a placeholder.
    /// </summary>
    public ComparisonCell User { get; }

    /// <summary>
    /// Gets the field the row compares, or <see langword="null"/> for the tags row.
    /// </summary>
    public FieldComparison? Field { get; init; }

    /// <summary>
    /// Gets the tag changes of the tags row; empty on a field row.
    /// </summary>
    public IReadOnlyList<TagComparison> TagChanges { get; init; } = [];

    /// <summary>
    /// Gets a value indicating whether the user value is the user's own edit.
    /// </summary>
    public bool IsEdited { get; init; }

    /// <summary>
    /// Gets a value indicating whether the user value is an AI value the user accepted.
    /// </summary>
    public bool IsAccepted { get; init; }

    /// <summary>
    /// Gets a value indicating whether the comparison shows the Your value column: some compared field has a user value.
    /// </summary>
    public bool ShowsUserColumn { get; init; }

    /// <summary>
    /// Gets the previous column's header, for the stacked card: "Previous AI", or "Current" for staged results.
    /// </summary>
    public string PreviousHeader { get; init; } = string.Empty;

    /// <summary>
    /// Gets the new column's header, for the stacked card: "New AI", or "Staged (…)" for staged results.
    /// </summary>
    public string NewHeader { get; init; } = string.Empty;

    /// <summary>
    /// Gets the note under a user-owned row's resolutions, e.g. "Your value stays unless you choose Accept new.".
    /// </summary>
    public string KeepNote { get; init; } = string.Empty;

    /// <summary>
    /// Gets the tooltip naming the runs of the row's analyzer when they aren't the ones in the header, or
    /// <see langword="null"/>.
    /// </summary>
    public string? RunsTip { get; init; }

    /// <summary>
    /// Gets the row's accessible name, e.g. "Title, changed. Previous: Beach. New: Beach day. Your value: Sunny day, edited".
    /// </summary>
    public string AccessibleName { get; init; } = string.Empty;

    /// <summary>
    /// Gets the resolutions the row offers, in Accept new, Keep current, Restore previous order; empty when the row has
    /// nothing to decide.
    /// </summary>
    public IReadOnlyList<ResolutionOptionViewModel> Options { get; private set; } = [];

    /// <summary>
    /// Gets a value indicating whether the row shows <see cref="KeepNote"/>: it has a user value and no Restore previous.
    /// </summary>
    public bool ShowsKeepNote { get; init; }

    /// <summary>
    /// Gets the radio group's name, unique to the row.
    /// </summary>
    public string GroupName { get; } = "Resolution-" + Guid.NewGuid().ToString("N");

    /// <summary>
    /// Gets a value indicating whether the row offers resolutions.
    /// </summary>
    public bool IsDecidable => Options.Count > 0;

    /// <summary>
    /// Gets the tag chips that take ✓ or ✕.
    /// </summary>
    public IEnumerable<ComparisonChip> DecidableChips => New.Chips.Where(chip => chip.IsDecidable);

    /// <summary>
    /// Gets or sets the chosen resolution, or <see langword="null"/> while undecided.
    /// </summary>
    [ObservableProperty]
    public partial FieldResolution? Choice { get; set; }

    /// <summary>
    /// Chooses a resolution if the row offers it.
    /// </summary>
    /// <param name="resolution">The resolution.</param>
    /// <returns><see langword="true"/> if the row offers it.</returns>
    public bool Choose(FieldResolution resolution)
    {
        if (!Options.Any(option => option.Resolution == resolution))
        {
            return false;
        }

        Choice = resolution;
        return true;
    }

    /// <summary>
    /// Sets the resolutions the row offers.
    /// </summary>
    /// <param name="options">The options.</param>
    internal void Offer(IReadOnlyList<ResolutionOptionViewModel> options) => Options = options;

    partial void OnChoiceChanged(FieldResolution? value)
    {
        foreach (var option in Options)
        {
            option.Refresh();
        }
    }
}

/// <summary>
/// One radio of a comparison row's resolution group (E08-S06-T02): Accept new, Keep current or Restore previous.
/// </summary>
/// <param name="row">The row.</param>
/// <param name="resolution">The resolution.</param>
/// <param name="label">The radio's text, e.g. "Accept new".</param>
/// <param name="accessibleName">The radio's accessible name, e.g. "Accept new for Title".</param>
public sealed class ResolutionOptionViewModel(ComparisonRowViewModel row, FieldResolution resolution, string label, string accessibleName) : ObservableObject
{
    /// <summary>
    /// Gets the resolution.
    /// </summary>
    public FieldResolution Resolution { get; } = resolution;

    /// <summary>
    /// Gets the radio's text.
    /// </summary>
    public string Label { get; } = label;

    /// <summary>
    /// Gets the radio's accessible name.
    /// </summary>
    public string AccessibleName { get; } = accessibleName;

    /// <summary>
    /// Gets the row's radio group name.
    /// </summary>
    public string GroupName => row.GroupName;

    /// <summary>
    /// Gets or sets a value indicating whether this resolution is the row's choice.
    /// </summary>
    public bool IsChecked
    {
        get => row.Choice == Resolution;
        set
        {
            if (value)
            {
                row.Choice = Resolution;
            }
            else if (row.Choice == Resolution)
            {
                row.Choice = null;
            }
        }
    }

    /// <summary>
    /// Tells the radio the row's choice changed.
    /// </summary>
    internal void Refresh() => OnPropertyChanged(nameof(IsChecked));
}
