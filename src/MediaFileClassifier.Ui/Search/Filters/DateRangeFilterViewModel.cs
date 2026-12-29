using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.Search.Filters;

/// <summary>
/// A preset list and a custom range for a <see cref="FilterValueKind.DateRange"/> filter (E10-S02-T01). The presets come
/// from <see cref="IFilterPresets"/>. A preset and a custom range exclude each other: picking one clears the other. The
/// last day of the custom range is inclusive here; the value's end is the next midnight.
/// </summary>
public sealed partial class DateRangeFilterViewModel : NoValueFilterViewModel
{
    private readonly DatePresetViewModel anyTime;
    private readonly DatePresetViewModel custom;
    private bool syncing;

    /// <summary>
    /// Initializes a new instance of the <see cref="DateRangeFilterViewModel"/> class.
    /// </summary>
    /// <param name="definition">The filter.</param>
    /// <param name="localizer">UI strings.</param>
    public DateRangeFilterViewModel(IFilterDefinition definition, Localizer localizer)
        : base(definition, localizer)
    {
        anyTime = new DatePresetViewModel(null, localizer.Get("Filter_AnyTime"));
        custom = new DatePresetViewModel(FilterPresetList.Custom, localizer.Get("Filter_Custom"));
        Presets =
        [
            anyTime,
            .. FilterPresetList.Of(definition).Select(preset => new DatePresetViewModel(preset.Id, TextOf(preset.DisplayNameKey, preset.Id))),
            custom,
        ];
        FromName = localizer.Format("Filter_NameFrom", Title);
        ToName = localizer.Format("Filter_NameTo", Title);
        SelectedPreset = anyTime;
    }

    /// <summary>
    /// Gets the presets, "any time" first.
    /// </summary>
    public IReadOnlyList<DatePresetViewModel> Presets { get; }

    /// <summary>
    /// Gets the accessible name of the first day's box.
    /// </summary>
    public string FromName { get; }

    /// <summary>
    /// Gets the accessible name of the last day's box.
    /// </summary>
    public string ToName { get; }

    /// <summary>
    /// Gets or sets the chosen preset.
    /// </summary>
    [ObservableProperty]
    public partial DatePresetViewModel SelectedPreset { get; set; }

    /// <summary>
    /// Gets or sets the first day of the custom range, or <see langword="null"/> for no start.
    /// </summary>
    [ObservableProperty]
    public partial DateTime? FromDate { get; set; }

    /// <summary>
    /// Gets or sets the last day of the custom range, or <see langword="null"/> for no end.
    /// </summary>
    [ObservableProperty]
    public partial DateTime? ToDate { get; set; }

    /// <inheritdoc />
    public override FilterValue? Value
    {
        get
        {
            var (first, last) = FromDate > ToDate ? (ToDate, FromDate) : (FromDate, ToDate);
            DateRangeValue value = SelectedPreset.Id is { } preset && preset != FilterPresetList.Custom
                ? new(preset, null, null)
                : new(null, first is { } from ? new DateTimeOffset(from.Date) : null, last is { } to ? new DateTimeOffset(to.Date.AddDays(1)) : null);
            value = value with { OrNone = OrNone };
            return value.IsEmpty ? null : value;
        }
    }

    /// <inheritdoc />
    public override string Describe(FilterValue value)
    {
        return value is DateRangeValue range ? WithNoValue(DescribeDays(range), range.OrNone) : string.Empty;
    }

    private string DescribeDays(DateRangeValue range)
    {
        if (range.Preset is { } preset)
        {
            return Presets.FirstOrDefault(item => item.Id == preset)?.Text ?? preset;
        }

        var from = range.From?.LocalDateTime.ToString("d", CultureInfo.CurrentCulture);
        var to = range.To?.LocalDateTime.AddDays(-1).ToString("d", CultureInfo.CurrentCulture);
        return (from, to) switch
        {
            ({ } start, { } end) => $"{start} – {end}",
            ({ } start, null) => Localizer.Format("Filter_DateFrom", start),
            (null, { } end) => Localizer.Format("Filter_DateUntil", end),
            _ => string.Empty,
        };
    }

    /// <inheritdoc />
    protected override void LoadCore(FilterValue? value)
    {
        var range = value as DateRangeValue;
        Silently(() =>
        {
            LoadNoValue(range is { OrNone: true });
            var own = range is { Preset: null, HasRange: true };
            SelectedPreset = Presets.FirstOrDefault(item => item.Id is not null && item.Id == range?.Preset) ?? (own ? custom : anyTime);
            if (range?.Preset is { } preset)
            {
                ShowDaysOf(preset);
            }
            else
            {
                FromDate = range?.From?.LocalDateTime.Date;
                ToDate = range?.To is { } to ? to.LocalDateTime.AddDays(-1).Date : null;
            }
        });
    }

    partial void OnSelectedPresetChanged(DatePresetViewModel value)
    {
        // A drop-down writes null back while its list is replaced; an own range is chosen by picking its dates.
        if (syncing || value is null)
        {
            return;
        }

        // Custom keeps the days shown and applies them as an own range.
        if (value.Id == FilterPresetList.Custom)
        {
            NotifyChanged();
            return;
        }

        Silently(() =>
        {
            if (value.Id is { } preset)
            {
                ShowDaysOf(preset);
            }
            else
            {
                FromDate = null;
                ToDate = null;
            }
        });
        NotifyChanged();
    }

    partial void OnFromDateChanged(DateTime? value) => OnCustomDateChanged(value);

    partial void OnToDateChanged(DateTime? value) => OnCustomDateChanged(value);

    private void ShowDaysOf(string preset)
    {
        var days = (Definition as IFilterPresetDates)?.DaysOf(preset);
        FromDate = days?.First;
        ToDate = days?.Last;
    }

    private void Silently(Action action)
    {
        syncing = true;
        try
        {
            action();
        }
        finally
        {
            syncing = false;
        }
    }

    private void OnCustomDateChanged(DateTime? value)
    {
        if (syncing)
        {
            return;
        }

        var own = FromDate is null && ToDate is null ? anyTime : custom;
        if (SelectedPreset != own)
        {
            Silently(() => SelectedPreset = own);
        }

        NotifyChanged();
    }
}
