using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.Search.Filters;

/// <summary>
/// A check box list for a <see cref="FilterValueKind.MultiSelect"/> filter (E10-S02-T01): a value matches any ticked
/// option. The options come from <see cref="IFilterOptions"/>.
/// </summary>
public sealed partial class MultiSelectFilterViewModel : FilterEditorViewModel, IFacetCountTarget
{
    // A list longer than this gets a search box (E11-S02-T05).
    private const int SearchThreshold = 8;

    // The choices of a custom field, without "No value" (E07-S06).
    private const int ChoiceSearchThreshold = 10;

    private readonly Dictionary<string, string> names = new(StringComparer.Ordinal);
    private FacetCounts? counts;
    private IReadOnlyList<string> pending = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="MultiSelectFilterViewModel"/> class.
    /// </summary>
    /// <param name="definition">The filter.</param>
    /// <param name="localizer">UI strings.</param>
    public MultiSelectFilterViewModel(IFilterDefinition definition, Localizer localizer)
        : base(definition, localizer)
    {
    }

    /// <summary>
    /// Gets the check boxes.
    /// </summary>
    public ObservableCollection<FilterOptionViewModel> Options { get; } = [];

    /// <summary>
    /// Gets the check boxes that match <see cref="Search"/>.
    /// </summary>
    public ObservableCollection<FilterOptionViewModel> VisibleOptions { get; } = [];

    /// <summary>
    /// Gets or sets the text the options are narrowed by.
    /// </summary>
    [ObservableProperty]
    public partial string Search { get; set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether the list is long enough to show a search box.
    /// </summary>
    public bool HasSearch => IsCustomField ? Options.Count - 1 > ChoiceSearchThreshold : Options.Count > SearchThreshold;

    /// <summary>
    /// Gets the search box's placeholder and accessible name, which says what the list holds.
    /// </summary>
    public string SearchPrompt => Localizer.Get(
        IsCustomField ? "Filter_Choice_Search" : Id == "file-format" ? "Filter_Format_Search" : "Filter_Collection_Search");

    /// <summary>
    /// Gets the accessible name of the list.
    /// </summary>
    public string ListName => Localizer.Format("Filter_NameFilter", Title);

    /// <summary>
    /// Gets a value indicating whether a search matches no option.
    /// </summary>
    public bool HasNoMatch => HasSearch && VisibleOptions.Count == 0;

    /// <summary>
    /// Gets a value indicating whether the options stand for things that can go away (see <see cref="IFilterOptions.ValuesAreEntities"/>).
    /// </summary>
    public bool ValuesAreEntities => Definition is IFilterOptions { ValuesAreEntities: true };

    private bool IsCustomField => Definition is ICustomFieldFilter;

    /// <summary>
    /// Gets a value indicating whether the options were loaded, so values missing from them can be told from values not
    /// loaded yet.
    /// </summary>
    public bool OptionsLoaded { get; private set; }

    /// <summary>
    /// Gets the values the options offer.
    /// </summary>
    public IEnumerable<string> OfferedValues => Options.Select(option => option.Value);

    /// <summary>
    /// Tells whether a stored value is one the options offer, with or without the mark for sub-options.
    /// </summary>
    /// <param name="value">The stored value.</param>
    /// <param name="offered">The values the options offer, from <see cref="OfferedValues"/>.</param>
    /// <returns>Whether it is offered.</returns>
    public static bool IsOffered(string value, IReadOnlySet<string> offered) => offered.Contains(SubOptionValue.Of(value));

    /// <summary>
    /// Describes each value of a state on its own, for a chip per value.
    /// </summary>
    /// <param name="value">The state's value.</param>
    /// <returns>Each value with its label.</returns>
    public IEnumerable<(string Value, string Text)> DescribeEach(FilterValue value) =>
        value is MultiSelectValue multi ? multi.Values.Select(item => (item, NameOf(item))) : [];

    /// <inheritdoc />
    public override FilterValue? Value
    {
        get
        {
            var ticked = Options
                .Where(option => option.IsChecked)
                .Select(option => option.HasChildren && option.IncludeSubOptions ? SubOptionValue.With(option.Value) : option.Value)
                .ToList();
            return ticked.Count == 0 ? null : new MultiSelectValue(ticked);
        }
    }

    /// <summary>
    /// Loads the options.
    /// </summary>
    /// <param name="cancellationToken">Cancels the load.</param>
    /// <returns>A task that completes when the options are there.</returns>
    public async Task LoadOptionsAsync(CancellationToken cancellationToken = default)
    {
        if (Definition is not IFilterOptions provider)
        {
            return;
        }

        var options = await provider.GetOptionsAsync(null, cancellationToken).ConfigureAwait(true);
        Options.Clear();
        names.Clear();
        foreach (var option in options)
        {
            var text = TextOf(option.DisplayNameKey, option.DisplayName ?? option.Value);
            names[option.Value] = text;
            var item = new FilterOptionViewModel(option.Value, text, Localizer, option.Depth, option.HasChildren, LabelOf(option.Value, text));
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(FilterOptionViewModel.IsChecked) or nameof(FilterOptionViewModel.IncludeSubOptions))
                {
                    // With or without its sub-collections is another count.
                    if (e.PropertyName == nameof(FilterOptionViewModel.IncludeSubOptions) && Definition is IItemsFacet)
                    {
                        item.Facet.MarkStale();
                    }

                    NotifyChanged();
                    NamedValuesChanged?.Invoke(this, EventArgs.Empty);
                }
            };
            if (counts is not null)
            {
                item.Facet.Show(counts, CountedValue(item));
            }

            Options.Add(item);
        }

        OptionsLoaded = true;
        ApplySearch();
        OnPropertyChanged(nameof(HasSearch));
        Load(new MultiSelectValue(pending));
    }

    partial void OnSearchChanged(string value) => ApplySearch();

    private void ApplySearch()
    {
        var text = Search.Trim();
        VisibleOptions.Clear();
        foreach (var option in Options.Where(option => text.Length == 0 || option.Text.Contains(text, StringComparison.CurrentCultureIgnoreCase)))
        {
            VisibleOptions.Add(option);
        }

        OnPropertyChanged(nameof(HasNoMatch));
        NamedValuesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public event EventHandler? NamedValuesChanged;

    /// <inheritdoc />
    IReadOnlyList<string>? IFacetCountTarget.NamedValues =>
        Definition is IItemsFacet ? [.. VisibleOptions.Select(CountedValue)] : null;

    /// <inheritdoc />
    void IFacetCountTarget.ShowCounts(FacetCounts? latest)
    {
        counts = latest;
        foreach (var option in Options)
        {
            // A collection the search box hides wasn't named: it has no number.
            option.Facet.Show(latest, CountedValue(option));
        }
    }

    /// <inheritdoc />
    void IFacetCountTarget.MarkCountsStale()
    {
        // A row made from now on mustn't show an earlier result's number as current.
        counts = null;
        foreach (var option in Options)
        {
            option.Facet.MarkStale();
        }
    }

    /// <inheritdoc />
    void IFacetCountTarget.MarkCountsLoading()
    {
        foreach (var option in Options)
        {
            option.Facet.MarkLoading();
        }
    }

    // A collection with "include" on is counted with its sub-collections, as ticking it would find them.
    private static string CountedValue(FilterOptionViewModel option) =>
        option.HasChildren && option.IncludeSubOptions ? SubOptionValue.With(option.Value) : option.Value;

    /// <inheritdoc />
    public override string Describe(FilterValue value) =>
        value is MultiSelectValue multi ? string.Join(", ", InListOrder(multi.Values).Select(NameOf)) : string.Empty;

    // A choice's value is an ID, so the stored order says nothing: the names go in the field's order.
    private IEnumerable<string> InListOrder(IReadOnlyList<string> values) =>
        IsCustomField && OptionsLoaded
            ? Options.Select(option => option.Value).Where(value => values.Contains(value, StringComparer.Ordinal))
            : values;

    // "No value" alone doesn't say of what.
    private string? LabelOf(string value, string text) =>
        IsCustomField && value == ICustomFieldFilter.NoValue ? Localizer.Format("Filter_Chip", Title, text) : null;

    // The option's name, and "+ sub-collections" after it when the value includes them and the option has some (E11-S04).
    private string NameOf(string value)
    {
        var id = SubOptionValue.Of(value);
        var name = names.GetValueOrDefault(id, id);
        return SubOptionValue.Includes(value) && Options.FirstOrDefault(option => option.Value == id)?.HasChildren == true
            ? Localizer.Format("Filter_WithSubCollections", name)
            : name;
    }

    /// <inheritdoc />
    protected override void LoadCore(FilterValue? value)
    {
        // The value may come before the options do (restored state): keep it for when they load.
        pending = value is MultiSelectValue multi ? multi.Values : [];
        foreach (var option in Options)
        {
            var stored = pending.FirstOrDefault(item => SubOptionValue.Of(item) == option.Value);
            option.IsChecked = stored is not null;
            option.IncludeSubOptions = stored is null || SubOptionValue.Includes(stored);
        }
    }
}
