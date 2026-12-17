using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.ViewModels.Setup;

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

    // The control that gets the focus when its step opens (D845-D848), before the step's first control.
    private static readonly string[] FirstControls = ["Tiers", "DownloadModels", "NameBox", "UseServer"];

    private SetupWizardViewModel? wizard;

    /// <summary>
    /// Initializes a new instance of the <see cref="SetupWizardView"/> class.
    /// </summary>
    public SetupWizardView()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (wizard is not null)
        {
            wizard.PropertyChanged -= OnWizardChanged;
        }

        wizard = DataContext as SetupWizardViewModel;
        if (wizard is not null)
        {
            wizard.PropertyChanged += OnWizardChanged;
        }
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

    private void OnWizardChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SetupWizardViewModel.Current))
        {
            // When a step opens, the focus goes to its first control (D845-D848), once its template is built.
            Dispatcher.UIThread.Post(FocusStep, DispatcherPriority.Loaded);
        }
    }

    private void FocusStep()
    {
        var controls = StepContent.GetVisualDescendants().OfType<InputElement>()
            .Where(control => control.Focusable && control.IsEffectivelyEnabled && control.IsEffectivelyVisible)
            .ToList();
        var first = FirstControls.Select(name => controls.FirstOrDefault(control => control.Name == name)).FirstOrDefault(control => control is not null)
            ?? controls.FirstOrDefault();
        if (first is ListBox { SelectedItem: { } selected } list && list.ContainerFromItem(selected) is { } container)
        {
            container.Focus(NavigationMethod.Tab);
        }
        else
        {
            first?.Focus(NavigationMethod.Tab);
        }
    }
}
