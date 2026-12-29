using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.Search.Filters;

/// <summary>
/// A control that, for a custom field, also has a "No value" tick box with a count (E07-S06): items without a value match
/// too. Other filters don't show it.
/// </summary>
public abstract class NoValueFilterViewModel : FilterEditorViewModel, IFacetCountTarget
{
    /// <summary>
    /// Initializes a new instance of the <see cref="NoValueFilterViewModel"/> class.
    /// </summary>
    /// <param name="definition">The filter.</param>
    /// <param name="localizer">UI strings.</param>
    protected NoValueFilterViewModel(IFilterDefinition definition, Localizer localizer)
        : base(definition, localizer)
    {
        if (definition is not ICustomFieldFilter)
        {
            return;
        }

        var text = localizer.Get("Filter_NoValue");
        NoValue = new FilterOptionViewModel(ICustomFieldFilter.NoValue, text, localizer, label: localizer.Format("Filter_Chip", Title, text));
        NoValue.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FilterOptionViewModel.IsChecked))
            {
                NotifyChanged();
            }
        };
    }

    /// <inheritdoc />
    public event EventHandler? NamedValuesChanged
    {
        add { }
        remove { }
    }

    /// <summary>
    /// Gets the "No value" tick box, or <see langword="null"/> for a filter without one.
    /// </summary>
    public FilterOptionViewModel? NoValue { get; }

    /// <summary>
    /// Gets a value indicating whether the filter has a "No value" tick box.
    /// </summary>
    public bool HasNoValue => NoValue is not null;

    /// <inheritdoc />
    bool IFacetCountTarget.HasCounts => HasNoValue;

    /// <inheritdoc />
    IReadOnlyList<string>? IFacetCountTarget.NamedValues => null;

    /// <summary>
    /// Gets a value indicating whether items without a value match.
    /// </summary>
    protected bool OrNone => NoValue is { IsChecked: true };

    /// <inheritdoc />
    void IFacetCountTarget.ShowCounts(FacetCounts? counts) => NoValue?.Facet.Show(counts, ICustomFieldFilter.NoValue);

    /// <inheritdoc />
    void IFacetCountTarget.MarkCountsStale() => NoValue?.Facet.MarkStale();

    /// <inheritdoc />
    void IFacetCountTarget.MarkCountsLoading() => NoValue?.Facet.MarkLoading();

    /// <summary>
    /// Ticks or clears "No value".
    /// </summary>
    /// <param name="orNone">Whether items without a value match.</param>
    protected void LoadNoValue(bool orNone) => NoValue?.IsChecked = orNone;

    /// <summary>
    /// Adds "No value" to a chip's text.
    /// </summary>
    /// <param name="text">The text of the values, or empty for none.</param>
    /// <param name="orNone">Whether items without a value match.</param>
    /// <returns>The text.</returns>
    protected string WithNoValue(string text, bool orNone)
    {
        if (!orNone)
        {
            return text;
        }

        var none = Localizer.Get("Filter_NoValue");
        return text.Length == 0 ? none : $"{text}, {none}";
    }
}
