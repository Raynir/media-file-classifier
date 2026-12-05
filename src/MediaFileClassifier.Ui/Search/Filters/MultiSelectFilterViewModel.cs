using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.Search.Filters;

/// <summary>
/// A check box list for a <see cref="FilterValueKind.MultiSelect"/> filter (E10-S02-T01): a value matches any ticked
/// option. The options come from <see cref="IFilterOptions"/>.
/// </summary>
public sealed partial class MultiSelectFilterViewModel : FilterEditorViewModel
{
    // A list longer than this gets a search box (E11-S02-T05).
    private const int SearchThreshold = 8;

    private readonly Dictionary<string, string> names = new(StringComparer.Ordinal);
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
    public bool HasSearch => Options.Count > SearchThreshold;

    /// <summary>
    /// Gets a value indicating whether a search matches no option.
    /// </summary>
    public bool HasNoMatch => HasSearch && VisibleOptions.Count == 0;

    /// <summary>
    /// Gets a value indicating whether the options stand for things that can go away (see <see cref="IFilterOptions.ValuesAreEntities"/>).
    /// </summary>
    public bool ValuesAreEntities => Definition is IFilterOptions { ValuesAreEntities: true };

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
    /// Describes each value of a state on its own, for a chip per value.
    /// </summary>
    /// <param name="value">The state's value.</param>
    /// <returns>Each value with its label.</returns>
    public IEnumerable<(string Value, string Text)> DescribeEach(FilterValue value) =>
        value is MultiSelectValue multi ? multi.Values.Select(item => (item, names.GetValueOrDefault(item, item))) : [];

    /// <inheritdoc />
    public override FilterValue? Value
    {
        get
        {
            var ticked = Options.Where(option => option.IsChecked).Select(option => option.Value).ToList();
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
            var item = new FilterOptionViewModel(option.Value, text, option.Count is { } count ? Format.Number(count) : null);
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(FilterOptionViewModel.IsChecked))
                {
                    NotifyChanged();
                }
            };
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
    }

    /// <inheritdoc />
    public override string Describe(FilterValue value) =>
        value is MultiSelectValue multi ? string.Join(", ", multi.Values.Select(item => names.GetValueOrDefault(item, item))) : string.Empty;

    /// <inheritdoc />
    protected override void LoadCore(FilterValue? value)
    {
        // The value may come before the options do (restored state): keep it for when they load.
        pending = value is MultiSelectValue multi ? multi.Values : [];
        foreach (var option in Options)
        {
            option.IsChecked = pending.Contains(option.Value, StringComparer.Ordinal);
        }
    }
}
