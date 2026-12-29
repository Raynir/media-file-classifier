using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;

namespace MediaFileClassifier.Ui.Controls;

/// <summary>
/// The stars of a rating field (E07-S06-T03, D1187): a click sets them, a click on the last set star clears them. One
/// keyboard stop: Left and Right change the value, 1 to 5 set it, 0 and Delete clear it.
/// </summary>
public sealed class RatingInput : TemplatedControl
{
    /// <summary>The number of stars set; 0 is none.</summary>
    public static readonly StyledProperty<int> ValueProperty =
        AvaloniaProperty.Register<RatingInput, int>(nameof(Value), defaultBindingMode: BindingMode.TwoWay);

    private readonly List<PathIcon> stars = [];
    private int? preview;

    /// <summary>Initializes a new instance of the <see cref="RatingInput"/> class.</summary>
    public RatingInput()
    {
        Focusable = true;

        // Review's Left and Right, and other shortcuts on these keys, leave them to the stars.
        Shortcuts.Shortcuts.SetOwnKeys(this, "Left Right Delete Back D0 D1 D2 D3 D4 D5 NumPad0 NumPad1 NumPad2 NumPad3 NumPad4 NumPad5");
        Background = Brushes.Transparent;
        AutomationProperties.SetControlTypeOverride(this, AutomationControlType.Slider);
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        for (var star = 1; star <= CustomFieldLimits.MaxRating; star++)
        {
            var icon = new PathIcon { Width = 20, Height = 20, [!PathIcon.ForegroundProperty] = this[!ForegroundProperty] };
            var cell = new Border { Padding = new Thickness(2), Background = Brushes.Transparent, Child = icon, Tag = star };
            cell.PointerEntered += (sender, _) => Preview((int)((Border)sender!).Tag!);
            cell.PointerPressed += OnStarPressed;
            stars.Add(icon);
            panel.Children.Add(cell);
        }

        panel.PointerExited += (_, _) => Preview(null);
        var frame = new Border { Child = panel, HorizontalAlignment = HorizontalAlignment.Left };
        Template = new Avalonia.Controls.Templates.FuncControlTemplate<RatingInput>((_, _) => frame);
    }

    /// <summary>Gets or sets the number of stars set; 0 is none.</summary>
    public int Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>Gets the number of filled stars shown: the value, or the hovered star's.</summary>
    internal int Shown => preview ?? Value;

    /// <summary>A click on a star: sets it, or clears the rating when it is the value already.</summary>
    /// <param name="star">The star, 1 to 5.</param>
    internal void Pick(int star)
    {
        Value = Value == star ? 0 : star;
        preview = null;
        Refresh();
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Refresh();
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ValueProperty)
        {
            Refresh();
        }
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        int? next = e.Key switch
        {
            Key.Left => Math.Max(0, Value - 1),
            Key.Right => Math.Min(CustomFieldLimits.MaxRating, Value + 1),
            Key.D0 or Key.NumPad0 or Key.Delete or Key.Back => 0,
            >= Key.D1 and <= Key.D5 => e.Key - Key.D0,
            >= Key.NumPad1 and <= Key.NumPad5 => e.Key - Key.NumPad0,
            _ => null,
        };
        if (next is { } value)
        {
            Value = value;
            e.Handled = true;
        }
    }

    private void OnStarPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            Focus();
            Pick((int)((Border)sender!).Tag!);
            e.Handled = true;
        }
    }

    private void Preview(int? star)
    {
        preview = star;
        Refresh();
    }

    private void Refresh()
    {
        for (var index = 0; index < stars.Count; index++)
        {
            if (this.TryFindResource(index < Shown ? "Icon.StarFilled" : "Icon.Star", out var resource) && resource is Geometry geometry)
            {
                stars[index].Data = geometry;
            }
        }
    }
}
