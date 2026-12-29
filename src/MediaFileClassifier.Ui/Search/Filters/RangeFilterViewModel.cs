using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.Search.Filters;

/// <summary>
/// The presets and From and To boxes of a <see cref="FilterValueKind.Range"/> filter (D1191). Both ends are included, and
/// a box left empty has no limit. A preset is a plain range, recognised by its limits. What is typed applies on Enter, on
/// leaving the box or <see cref="ApplyDelay"/> after typing; an unreadable value or a From above To isn't applied.
/// </summary>
public sealed partial class RangeFilterViewModel : NoValueFilterViewModel, IDisposable
{
    private readonly TimeProvider clock;
    private readonly DatePresetViewModel any;
    private readonly DatePresetViewModel custom;
    private readonly IReadOnlyList<FilterPreset> ranges;
    private UiTimer? timer;
    private RangeValue? applied;
    private bool syncing;

    // Which boxes were typed in since they were last filled. The other keeps its exact value, which its text may round.
    private bool minTyped;
    private bool maxTyped;

    /// <summary>
    /// Initializes a new instance of the <see cref="RangeFilterViewModel"/> class.
    /// </summary>
    /// <param name="definition">The filter.</param>
    /// <param name="localizer">The localizer.</param>
    /// <param name="clock">The clock of the delay after typing, or <see langword="null"/> for the system's.</param>
    public RangeFilterViewModel(IFilterDefinition definition, Localizer localizer, TimeProvider? clock = null)
        : base(definition, localizer)
    {
        this.clock = clock ?? TimeProvider.System;
        if (definition is IFilterRangeInfo info)
        {
            Format = info.Format;
            Unit = info.Unit ?? (info.UnitKey is null ? null : localizer.Find(info.UnitKey));
            Minimum = info.Minimum;
            Maximum = info.Maximum;
        }

        ranges = FilterPresetList.Of(definition);
        any = new DatePresetViewModel(null, TextOf($"{definition.DisplayNameKey}_Any", localizer.Get("Filter_Any")));
        custom = new DatePresetViewModel(FilterPresetList.Custom, localizer.Get("Filter_Custom"));
        Presets = [any, .. ranges.Select(preset => new DatePresetViewModel(preset.Id, TextOf(preset.DisplayNameKey, preset.Id))), custom];
        SelectedPreset = any;
        var boxUnit = Format switch
        {
            RangeFormat.Duration => "Filter_Unit_Minutes",
            RangeFormat.FileSize => "Filter_Unit_Megabytes",
            _ => null,
        };
        var from = localizer.Format("Filter_NameFrom", Title);
        var to = localizer.Format("Filter_NameTo", Title);
        MinName = boxUnit is null ? from : localizer.Format("Filter_NameInUnit", from, localizer.Get(boxUnit));
        MaxName = boxUnit is null ? to : localizer.Format("Filter_NameInUnit", to, localizer.Get(boxUnit));
    }

    /// <summary>
    /// Gets how long after the last key what was typed applies.
    /// </summary>
    public static TimeSpan ApplyDelay { get; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Gets how the boxes read their values.
    /// </summary>
    public RangeFormat Format { get; }

    /// <summary>
    /// Gets the unit shown after the boxes, or <see langword="null"/>.
    /// </summary>
    public string? Unit { get; }

    /// <summary>
    /// Gets the lowest value the boxes take, or <see langword="null"/>.
    /// </summary>
    public double? Minimum { get; }

    /// <summary>
    /// Gets the highest value the boxes take, or <see langword="null"/>.
    /// </summary>
    public double? Maximum { get; }

    /// <summary>
    /// Gets the choices of the drop-down: any, the filter's presets and an own range.
    /// </summary>
    public IReadOnlyList<DatePresetViewModel> Presets { get; }

    /// <summary>
    /// Gets a value indicating whether the filter has presets to offer.
    /// </summary>
    public bool HasPresets => ranges.Count > 0;

    /// <summary>
    /// Gets the accessible name of the From box.
    /// </summary>
    public string MinName { get; }

    /// <summary>
    /// Gets the accessible name of the To box.
    /// </summary>
    public string MaxName { get; }

    /// <summary>
    /// Gets or sets the chosen choice.
    /// </summary>
    [ObservableProperty]
    public partial DatePresetViewModel SelectedPreset { get; set; }

    /// <summary>
    /// Gets or sets the text of the From box.
    /// </summary>
    [ObservableProperty]
    public partial string MinText { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the text of the To box.
    /// </summary>
    [ObservableProperty]
    public partial string MaxText { get; set; } = string.Empty;

    /// <summary>
    /// Gets why what was typed isn't applied, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    /// <summary>
    /// Gets a value indicating whether <see cref="Error"/> shows.
    /// </summary>
    public bool HasError => Error is not null;

    /// <inheritdoc />
    public override FilterValue? Value => OrNone ? (applied ?? new RangeValue(null, null)) with { OrNone = true } : applied;

    /// <inheritdoc />
    public override string Describe(FilterValue value)
    {
        return value is RangeValue range ? WithNoValue(DescribeRange(range), range.OrNone) : string.Empty;
    }

    private string DescribeRange(RangeValue range)
    {
        if (PresetOf(range) is { } preset)
        {
            return preset.Text;
        }

        string Text(double end) => RangeText.Chip(end, Format, Unit, Localizer);
        return (range.Min, range.Max) switch
        {
            // The unit of a custom field goes after both numbers: "5 – 20 km".
            ({ } min, { } max) when Format == RangeFormat.Exact => Localizer.Format("Filter_RangeBetween", RangeText.Chip(min, Format, null, Localizer), Text(max)),
            ({ } min, { } max) => Localizer.Format("Filter_RangeBetween", Text(min), Text(max)),
            ({ } min, null) => Localizer.Format("Filter_RangeOver", Text(min)),
            (null, { } max) => Localizer.Format("Filter_RangeUpTo", Text(max)),
            _ => string.Empty,
        };
    }

    /// <inheritdoc />
    public override void Normalize() => Apply();

    /// <summary>
    /// Applies what is in the boxes, if it can be read.
    /// </summary>
    [RelayCommand]
    public void Apply()
    {
        timer?.Stop();
        if (!minTyped && !maxTyped)
        {
            return;
        }

        var min = applied?.Min;
        var max = applied?.Max;
        if ((minTyped && !TryRead(MinText, out min)) || (maxTyped && !TryRead(MaxText, out max)))
        {
            Error = Localizer.Get(Format switch
            {
                RangeFormat.Duration => "Filter_InvalidDuration",
                RangeFormat.FileSize => "Filter_InvalidSize",
                _ => "Filter_InvalidNumber",
            });
            return;
        }

        if (min > max)
        {
            Error = Localizer.Get("Filter_FromAboveTo");
            return;
        }

        Error = null;
        (minTyped, maxTyped) = (false, false);
        var range = new RangeValue(min, max);
        var value = range.IsEmpty ? null : range;
        if (!Equals(value, applied))
        {
            applied = value;
            Select(value);
            NotifyChanged();
        }
        else
        {
            Select(value);
        }
    }

    /// <inheritdoc />
    public void Dispose() => timer?.Dispose();

    /// <inheritdoc />
    protected override void LoadCore(FilterValue? value)
    {
        timer?.Stop();
        var range = value as RangeValue;
        LoadNoValue(range is { OrNone: true });
        applied = range is { HasRange: true } ? range with { OrNone = false } : null;
        Error = null;
        Select(applied);
        Show(applied);
    }

    partial void OnMinTextChanged(string value)
    {
        minTyped |= !syncing;
        Typed();
    }

    partial void OnMaxTextChanged(string value)
    {
        maxTyped |= !syncing;
        Typed();
    }

    partial void OnSelectedPresetChanged(DatePresetViewModel value)
    {
        // A drop-down writes null back while its list is replaced; an own range is chosen by typing it.
        if (syncing || value is null || value.Id == FilterPresetList.Custom)
        {
            return;
        }

        timer?.Stop();
        var preset = ranges.FirstOrDefault(range => range.Id == value.Id);
        applied = preset is null ? null : new RangeValue(preset.Min, preset.Max);
        Error = null;
        Show(applied);
        NotifyChanged();
    }

    private DatePresetViewModel? PresetOf(RangeValue range) =>
        ranges.FirstOrDefault(preset => preset.Min == range.Min && preset.Max == range.Max) is { } match
            ? Presets.First(choice => choice.Id == match.Id)
            : null;

    private void Select(RangeValue? range) =>
        Silently(() => SelectedPreset = range is null ? any : PresetOf(range) ?? custom);

    private void Show(RangeValue? range) =>
        Silently(() =>
        {
            (minTyped, maxTyped) = (false, false);
            MinText = range?.Min is { } min ? RangeText.Box(min, Format, CultureInfo.CurrentCulture) : string.Empty;
            MaxText = range?.Max is { } max ? RangeText.Box(max, Format, CultureInfo.CurrentCulture) : string.Empty;
        });

    private void Silently(Action action)
    {
        var before = syncing;
        syncing = true;
        try
        {
            action();
        }
        finally
        {
            syncing = before;
        }
    }

    private void Typed()
    {
        if (syncing)
        {
            return;
        }

        if (timer is null)
        {
            timer = new UiTimer(clock, ApplyDelay);
            timer.Tick += (_, _) => Apply();
        }

        timer.Stop();
        timer.Start();
    }

    private bool TryRead(string text, out double? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (RangeText.Parse(text, Format, CultureInfo.CurrentCulture) is not { } number)
        {
            return false;
        }

        value = Math.Clamp(number, Minimum ?? double.MinValue, Maximum ?? double.MaxValue);
        return true;
    }
}
