using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;

namespace MediaFileClassifier.Ui.Controls;

/// <summary>
/// A time of day in the system's 12- or 24-hour form. Up and Down change the part the caret is in, digits
/// type it, and Enter or leaving the box takes the value.
/// </summary>
public sealed class TimeBox : TextBox
{
    /// <summary>
    /// The time shown.
    /// </summary>
    public static readonly StyledProperty<TimeOnly> TimeProperty =
        AvaloniaProperty.Register<TimeBox, TimeOnly>(nameof(Time), defaultBindingMode: BindingMode.TwoWay);

    /// <summary>
    /// Initializes a new instance of the <see cref="TimeBox"/> class.
    /// </summary>
    public TimeBox() => Text = Format(Time);

    /// <summary>
    /// Gets or sets the time.
    /// </summary>
    public TimeOnly Time
    {
        get => GetValue(TimeProperty);
        set => SetValue(TimeProperty, value);
    }

    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(TextBox);

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TimeProperty)
        {
            Text = Format(Time);
        }
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Up or Key.Down)
        {
            Step(e.Key == Key.Up ? 1 : -1);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter)
        {
            Commit();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    /// <inheritdoc />
    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        Commit();
    }

    private static string Format(TimeOnly time) => time.ToString("t", CultureInfo.CurrentCulture);

    // Text that isn't a time goes back to the last one.
    private void Commit()
    {
        if (TimeOnly.TryParse(Text, CultureInfo.CurrentCulture, out var typed))
        {
            SetCurrentValue(TimeProperty, new TimeOnly(typed.Hour, typed.Minute));
        }

        Text = Format(Time);
    }

    private void Step(int direction)
    {
        var caret = CaretIndex;
        var text = Text ?? string.Empty;
        Commit();

        var format = CultureInfo.CurrentCulture.DateTimeFormat;
        var designator = Time.Hour < 12 ? format.AMDesignator : format.PMDesignator;
        var designatorAt = designator.Length > 0 ? text.IndexOf(designator, StringComparison.CurrentCultureIgnoreCase) : -1;
        var separator = text.IndexOf(format.TimeSeparator, StringComparison.Ordinal);
        var next = designatorAt >= 0 && caret >= designatorAt && caret <= designatorAt + designator.Length && (designatorAt == 0 || caret > designatorAt)
            ? Time.AddHours(12)
            : separator >= 0 && caret > separator
                ? new TimeOnly(Time.Hour, (Time.Minute + direction + 60) % 60)
                : Time.AddHours(direction);
        SetCurrentValue(TimeProperty, next);
        CaretIndex = Math.Min(caret, Text?.Length ?? 0);
    }
}
