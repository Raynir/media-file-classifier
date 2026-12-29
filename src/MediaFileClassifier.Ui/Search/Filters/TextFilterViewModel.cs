using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.Search.Filters;

/// <summary>
/// The "contains" box of a <see cref="FilterValueKind.Text"/> filter (E07-S06). What is typed applies on Enter, on leaving
/// the box or <see cref="RangeFilterViewModel.ApplyDelay"/> after typing.
/// </summary>
public sealed partial class TextFilterViewModel : NoValueFilterViewModel, IDisposable
{
    private readonly TimeProvider clock;
    private UiTimer? timer;
    private string applied = string.Empty;
    private bool syncing;

    /// <summary>
    /// Initializes a new instance of the <see cref="TextFilterViewModel"/> class.
    /// </summary>
    /// <param name="definition">The filter.</param>
    /// <param name="localizer">The localizer.</param>
    /// <param name="clock">The clock of the delay after typing, or <see langword="null"/> for the system's.</param>
    public TextFilterViewModel(IFilterDefinition definition, Localizer localizer, TimeProvider? clock = null)
        : base(definition, localizer)
    {
        this.clock = clock ?? TimeProvider.System;
        BoxName = localizer.Format("Filter_NameContains", Title);
    }

    /// <summary>
    /// Gets the longest text the box takes.
    /// </summary>
    public static int MaxLength => CustomFieldLimits.TextLength;

    /// <summary>
    /// Gets the accessible name of the box.
    /// </summary>
    public string BoxName { get; }

    /// <summary>
    /// Gets or sets the text of the box.
    /// </summary>
    [ObservableProperty]
    public partial string Text { get; set; } = string.Empty;

    /// <inheritdoc />
    public override FilterValue? Value
    {
        get
        {
            var value = new TextValue(applied) { OrNone = OrNone };
            return value.IsEmpty ? null : value;
        }
    }

    /// <inheritdoc />
    public override string Describe(FilterValue value) => value is TextValue text
        ? WithNoValue(text.Text.Length == 0 ? string.Empty : Localizer.Format("Filter_TextContains", text.Text), text.OrNone)
        : string.Empty;

    /// <inheritdoc />
    public override void Normalize() => Apply();

    /// <summary>
    /// Applies what is in the box.
    /// </summary>
    [RelayCommand]
    public void Apply()
    {
        timer?.Stop();
        var typed = (Text ?? string.Empty).Trim();
        if (typed != applied)
        {
            applied = typed;
            NotifyChanged();
        }
    }

    /// <inheritdoc />
    public void Dispose() => timer?.Dispose();

    /// <inheritdoc />
    protected override void LoadCore(FilterValue? value)
    {
        timer?.Stop();
        var text = value as TextValue;
        applied = text?.Text ?? string.Empty;
        LoadNoValue(text is { OrNone: true });
        syncing = true;
        Text = applied;
        syncing = false;
    }

    partial void OnTextChanged(string value)
    {
        if (syncing)
        {
            return;
        }

        if (timer is null)
        {
            timer = new UiTimer(clock, RangeFilterViewModel.ApplyDelay);
            timer.Tick += (_, _) => Apply();
        }

        timer.Stop();
        timer.Start();
    }
}
