using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.ViewModels.Review;

namespace MediaFileClassifier.Ui.Views.Review;

/// <summary>
/// Single-item review (E08-S02). The keys come from the shortcut system (scope <c>review</c>); this class keeps the
/// keyboard in the view, swaps the editor between read-only and editing, follows the window width and answers the
/// view model's requests for Fit / 1:1.
/// </summary>
public partial class SingleReviewView : UserControl
{
    /// <summary>
    /// Window width under which the preview sits on top and the result pane scrolls below it (D631).
    /// </summary>
    internal const double NarrowWidth = 800;

    /// <summary>
    /// Window width under which the preview takes 55 % of the width.
    /// </summary>
    internal const double MediumWidth = 1100;

    private TopLevel? topLevel;
    private SingleReviewViewModel? model;
    private bool? narrow;

    /// <summary>
    /// Initializes a new instance of the <see cref="SingleReviewView"/> class.
    /// </summary>
    public SingleReviewView()
    {
        InitializeComponent();
        EditorView.IsReadOnlyMode = true;
        AddHandler(KeyDownEvent, OnEditingKeyDown, RoutingStrategies.Tunnel);
        AddHandler(LostFocusEvent, (_, _) => Dispatcher.UIThread.Post(KeepFocus));
    }

    /// <summary>
    /// Gets a value indicating whether the stacked layout is shown.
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

        // The page opened from a button elsewhere: the keyboard follows it, so the shortcuts work at once.
        Dispatcher.UIThread.Post(() => Focus(NavigationMethod.Tab));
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
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (model is not null)
        {
            model.PropertyChanged -= OnModelChanged;
            model.ZoomToggleRequested -= OnZoomToggleRequested;
            model.EditStarted -= OnEditStarted;
        }

        model = DataContext as SingleReviewViewModel;
        if (model is not null)
        {
            model.PropertyChanged += OnModelChanged;
            model.ZoomToggleRequested += OnZoomToggleRequested;
            model.EditStarted += OnEditStarted;
            EditorView.IsReadOnlyMode = !model.IsEditing;
        }
    }

    /// <inheritdoc />
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        UpdateLayoutMode();
    }

    // While editing, Esc cancels the edit and Ctrl+Enter saves (D019), before the editor's own keys see them.
    private void OnEditingKeyDown(object? sender, KeyEventArgs e)
    {
        if (model is not { IsEditing: true } editing)
        {
            return;
        }

        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            editing.CancelEdit();
            e.Handled = true;
            Dispatcher.UIThread.Post(() => Focus(NavigationMethod.Directional));
        }
        else if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control)
        {
            _ = editing.SaveEditAsync();
            e.Handled = true;
        }
    }

    private void OnModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SingleReviewViewModel.IsEditing):
                EditorView.IsReadOnlyMode = model?.IsEditing != true;
                break;
            case nameof(SingleReviewViewModel.Item):
            case nameof(SingleReviewViewModel.IsEnded):
                // A step keeps the keyboard in the view, e.g. after the focused button went disabled.
                Dispatcher.UIThread.Post(KeepFocus);
                break;
        }
    }

    private void KeepFocus()
    {
        if (model?.IsEditing == true)
        {
            return;
        }

        if (model?.IsActive != true)
        {
            return;
        }

        // The focus is lost when its control goes disabled or hidden, or a reload elsewhere clears it: it comes back
        // to the view, so the shortcuts keep working. A menu or a dialog that holds it is left alone.
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        if (focused is null || (this.IsVisualAncestorOf(focused) && (!focused.IsEffectivelyEnabled || !focused.IsEffectivelyVisible)))
        {
            Focus(NavigationMethod.Directional);
        }
    }

    private void OnEditStarted(object? sender, EventArgs e) => Dispatcher.UIThread.Post(EditorView.FocusFirstField);

    private void OnZoomToggleRequested(object? sender, EventArgs e)
    {
        if (Math.Abs(Preview.Zoom - 1) < 0.001)
        {
            Preview.Fit();
        }
        else
        {
            Preview.ActualSize();
        }
    }

    private void OnTopLevelChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == BoundsProperty)
        {
            UpdateLayoutMode();
        }
    }

    // 800 to 1099 px: the preview takes 55 %; under 800 px it sits on top and the pane scrolls below it (D631).
    private void UpdateLayoutMode()
    {
        var width = topLevel?.Bounds.Width ?? Bounds.Width;
        var height = topLevel?.Bounds.Height ?? Bounds.Height;
        var isNarrow = width > 0 && width < NarrowWidth;
        if (isNarrow)
        {
            PreviewPane.Width = double.NaN;
            PreviewPane.Height = Math.Max(150, height * 0.45);
        }
        else
        {
            PreviewPane.Height = double.NaN;
            PreviewPane.Width = Bounds.Width <= 0 ? double.NaN : Bounds.Width * (width < MediumWidth ? 0.55 : 0.5);
        }

        if (narrow == isNarrow)
        {
            return;
        }

        narrow = isNarrow;
        DockPanel.SetDock(PreviewPane, isNarrow ? Dock.Top : Dock.Left);
        PreviewPane.Margin = isNarrow ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 16, 0);
    }
}
