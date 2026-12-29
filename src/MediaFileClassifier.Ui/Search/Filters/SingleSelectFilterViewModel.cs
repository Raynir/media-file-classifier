using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.Search.Filters;

/// <summary>
/// A drop-down for a <see cref="FilterValueKind.SingleSelect"/> filter, such as a rating of 3 stars and up (E07-S06). Its
/// first entry is Any, and the others show their counts.
/// </summary>
public sealed partial class SingleSelectFilterViewModel : FilterEditorViewModel, IFacetCountTarget
{
    private readonly FilterOptionViewModel any;

    /// <summary>
    /// Initializes a new instance of the <see cref="SingleSelectFilterViewModel"/> class.
    /// </summary>
    /// <param name="definition">The filter, whose options are a fixed list.</param>
    /// <param name="localizer">The localizer.</param>
    public SingleSelectFilterViewModel(IFilterDefinition definition, Localizer localizer)
        : base(definition, localizer)
    {
        any = new FilterOptionViewModel(string.Empty, localizer.Get("Filter_Any"), localizer);
        Options = [any, .. FilterPresetList.Of(definition).Select(option => new FilterOptionViewModel(option.Id, TextOf(option.DisplayNameKey, option.Id), localizer))];
        BoxName = localizer.Format("Filter_NameAtLeast", Title);
        Selected = any;
    }

    /// <inheritdoc />
    public event EventHandler? NamedValuesChanged
    {
        add { }
        remove { }
    }

    /// <summary>
    /// Gets the entries, Any first.
    /// </summary>
    public IReadOnlyList<FilterOptionViewModel> Options { get; }

    /// <summary>
    /// Gets the accessible name of the drop-down.
    /// </summary>
    public string BoxName { get; }

    /// <summary>
    /// Gets or sets the chosen entry.
    /// </summary>
    [ObservableProperty]
    public partial FilterOptionViewModel Selected { get; set; }

    /// <inheritdoc />
    public override FilterValue? Value => Selected is { } chosen && chosen != any ? new MultiSelectValue([chosen.Value]) : null;

    /// <inheritdoc />
    IReadOnlyList<string>? IFacetCountTarget.NamedValues =>
        Definition is IItemsFacet ? [.. Options.Skip(1).Select(option => option.Value)] : null;

    /// <inheritdoc />
    public override string Describe(FilterValue value) => value is MultiSelectValue { Values: [var single] }
        ? Options.FirstOrDefault(option => option.Value == single)?.Text ?? single
        : string.Empty;

    /// <inheritdoc />
    void IFacetCountTarget.ShowCounts(FacetCounts? counts)
    {
        foreach (var option in Options.Skip(1))
        {
            option.Facet.Show(counts, option.Value);
        }
    }

    /// <inheritdoc />
    void IFacetCountTarget.MarkCountsStale()
    {
        foreach (var option in Options)
        {
            option.Facet.MarkStale();
        }
    }

    /// <inheritdoc />
    void IFacetCountTarget.MarkCountsLoading()
    {
        foreach (var option in Options.Skip(1))
        {
            option.Facet.MarkLoading();
        }
    }

    /// <inheritdoc />
    protected override void LoadCore(FilterValue? value) =>
        Selected = value is MultiSelectValue { Values: [var single] } ? Options.FirstOrDefault(option => option.Value == single) ?? any : any;

    partial void OnSelectedChanged(FilterOptionViewModel value)
    {
        // A drop-down writes null back while its list is replaced.
        if (value is not null)
        {
            NotifyChanged();
        }
    }
}
