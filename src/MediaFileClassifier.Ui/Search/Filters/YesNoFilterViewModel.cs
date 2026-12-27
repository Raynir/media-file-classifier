using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.Search.Filters;

/// <summary>
/// Any, Yes or No for a <see cref="FilterValueKind.Boolean"/> filter that states a fact about an item (D1192). Any means
/// the filter isn't set.
/// </summary>
public sealed class YesNoFilterViewModel : FilterEditorViewModel
{
    private bool? position;

    /// <summary>
    /// Initializes a new instance of the <see cref="YesNoFilterViewModel"/> class.
    /// </summary>
    /// <param name="definition">The filter.</param>
    /// <param name="localizer">The localizer.</param>
    public YesNoFilterViewModel(IFilterDefinition definition, Localizer localizer)
        : base(definition, localizer)
    {
        NoNote = definition is IFilterNoNote note ? localizer.Get(note.NoNoteKey) : null;
    }

    /// <summary>
    /// Gets the line shown under the switch while it is at No, or <see langword="null"/> for none.
    /// </summary>
    public string? NoNote { get; }

    /// <summary>
    /// Gets a value indicating whether <see cref="NoNote"/> shows.
    /// </summary>
    public bool ShowsNoNote => IsNo && NoNote is not null;

    /// <summary>
    /// Gets or sets a value indicating whether the switch is at Any.
    /// </summary>
    public bool IsAny
    {
        get => position is null;
        set => Choose(value, null);
    }

    /// <summary>
    /// Gets or sets a value indicating whether the switch is at Yes.
    /// </summary>
    public bool IsYes
    {
        get => position == true;
        set => Choose(value, true);
    }

    /// <summary>
    /// Gets or sets a value indicating whether the switch is at No.
    /// </summary>
    public bool IsNo
    {
        get => position == false;
        set => Choose(value, false);
    }

    /// <inheritdoc />
    public override FilterValue? Value => position is { } chosen ? new BooleanValue(chosen) : null;

    /// <inheritdoc />
    public override string Describe(FilterValue value) => value is BooleanValue { Value: false } ? Localizer.Get("Filter_No") : Localizer.Get("Filter_Yes");

    /// <summary>
    /// Moves the switch one place, stopping at its ends.
    /// </summary>
    /// <param name="delta">-1 towards Any, 1 towards No.</param>
    public void Move(int delta)
    {
        // The places are Any, Yes, No.
        var index = position switch { null => 0, true => 1, _ => 2 };
        bool? next = Math.Clamp(index + delta, 0, 2) switch { 0 => null, 1 => true, _ => false };
        Choose(true, next);
    }

    /// <inheritdoc />
    protected override void LoadCore(FilterValue? value)
    {
        position = value is BooleanValue boolean ? boolean.Value : null;
        RaisePositionChanged();
    }

    // A radio button unticked by its group says false; only the one ticked changes the value.
    private void Choose(bool chosen, bool? next)
    {
        if (!chosen || position == next)
        {
            return;
        }

        position = next;
        RaisePositionChanged();
        NotifyChanged();
    }

    private void RaisePositionChanged()
    {
        OnPropertyChanged(nameof(IsAny));
        OnPropertyChanged(nameof(IsYes));
        OnPropertyChanged(nameof(IsNo));
        OnPropertyChanged(nameof(ShowsNoNote));
    }
}
