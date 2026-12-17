using Avalonia;
using Avalonia.Controls;

namespace MediaFileClassifier.Ui.Views.Setup;

/// <summary>
/// The setup wizard (E19-S07-T01). Under <see cref="NarrowWidth"/> the step list collapses into the "Step 3 of 6"
/// heading.
/// </summary>
public partial class SetupWizardView : UserControl
{
    /// <summary>
    /// The width under which the step list collapses.
    /// </summary>
    public const double NarrowWidth = 720;

    /// <summary>
    /// Initializes a new instance of the <see cref="SetupWizardView"/> class.
    /// </summary>
    public SetupWizardView()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty)
        {
            var narrow = Bounds.Width < NarrowWidth;
            StepList.IsVisible = !narrow;
            StepOf.IsVisible = narrow;
        }
    }
}
