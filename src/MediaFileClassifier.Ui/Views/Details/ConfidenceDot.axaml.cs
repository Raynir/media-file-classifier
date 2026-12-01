using Avalonia;
using Avalonia.Controls;
using MediaFileClassifier.Ui.Details;

namespace MediaFileClassifier.Ui.Views.Details;

/// <summary>
/// The confidence dot of an AI value or tag (E08-S05-T02): its shape follows <see cref="Level"/>.
/// </summary>
public sealed partial class ConfidenceDot : UserControl
{
    /// <summary>
    /// The <see cref="Level"/> property.
    /// </summary>
    public static readonly StyledProperty<ConfidenceLevel> LevelProperty =
        AvaloniaProperty.Register<ConfidenceDot, ConfidenceLevel>(nameof(Level));

    /// <summary>
    /// Initializes a new instance of the <see cref="ConfidenceDot"/> class.
    /// </summary>
    public ConfidenceDot()
    {
        InitializeComponent();
        Apply(Level);
    }

    /// <summary>
    /// Gets or sets the level the dot shows.
    /// </summary>
    public ConfidenceLevel Level
    {
        get => GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LevelProperty)
        {
            Apply(change.GetNewValue<ConfidenceLevel>());
        }
    }

    private void Apply(ConfidenceLevel level)
    {
        Filled.IsVisible = level == ConfidenceLevel.High;
        Half.IsVisible = level == ConfidenceLevel.Medium;
        Classes.Set("Low", level == ConfidenceLevel.Low);
    }
}
