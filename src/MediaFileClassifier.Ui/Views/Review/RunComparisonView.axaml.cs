using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Threading;
using MediaFileClassifier.Ui.ViewModels.Review;

namespace MediaFileClassifier.Ui.Views.Review;

/// <summary>
/// The re-analysis comparison (E08-S06-T01). Esc closes it; under 800 px the fields become stacked cards.
/// </summary>
public partial class RunComparisonView : UserControl
{
    /// <summary>
    /// Window width under which each field is a stacked card and the preview a strip on top.
    /// </summary>
    internal const double NarrowWidth = 800;

    /// <summary>
    /// Window width under which the preview takes 30 % instead of 35 %.
    /// </summary>
    internal const double MediumWidth = 1100;

    private const double PreviewStripHeight = 120;

    private TopLevel? topLevel;
    private bool? narrow;

    /// <summary>
    /// Initializes a new instance of the <see cref="RunComparisonView"/> class.
    /// </summary>
    public RunComparisonView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Gets a value indicating whether the stacked-card layout is shown.
    /// </summary>
    internal bool IsNarrow => narrow == true;

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is not null)
        {
            topLevel.PropertyChanged += OnTopLevelChanged;
        }

        UpdateLayoutMode();

        // The page opened from a link elsewhere: the keyboard follows it, so Esc closes it.
        Dispatcher.UIThread.Post(() => CloseButton.Focus(NavigationMethod.Tab));
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (topLevel is not null)
        {
            topLevel.PropertyChanged -= OnTopLevelChanged;
            topLevel = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || DataContext is not RunComparisonViewModel model || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            model.CloseCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnTopLevelChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == BoundsProperty)
        {
            UpdateLayoutMode();
        }
    }

    // The spec's breakpoints are window widths: under 800 px stacked cards, 800 to 1099 px a 30 % preview, then 35 %.
    private void UpdateLayoutMode()
    {
        var width = topLevel?.Bounds.Width ?? Bounds.Width;
        var isNarrow = width > 0 && width < NarrowWidth;
        // The page fills the browser's place, not the whole window: the preview takes its share of that.
        PreviewPane.Width = isNarrow || Bounds.Width <= 0 ? double.NaN : Bounds.Width * (width < MediumWidth ? 0.30 : 0.35);
        if (narrow == isNarrow)
        {
            return;
        }

        narrow = isNarrow;
        DockPanel.SetDock(PreviewPane, isNarrow ? Dock.Top : Dock.Left);
        PreviewPane.Height = isNarrow ? PreviewStripHeight : double.NaN;
        PreviewPane.Margin = isNarrow ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 16, 0);
        ColumnHeaders.IsVisible = !isNarrow;
        var template = (IDataTemplate)Resources[isNarrow ? "CardTemplate" : "RowTemplate"]!;
        ChangedList.ItemTemplate = template;
        UnchangedList.ItemTemplate = template;
    }

    /// <inheritdoc />
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        UpdateLayoutMode();
    }
}
