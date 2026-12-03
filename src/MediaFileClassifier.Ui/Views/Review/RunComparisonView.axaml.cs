using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Domain.Metadata;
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
    private RunComparisonViewModel? model;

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
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (model is not null)
        {
            model.Applied -= OnApplied;
        }

        model = DataContext as RunComparisonViewModel;
        if (model is not null)
        {
            model.Applied += OnApplied;
        }
    }

    // The applied rows lost their radios and Apply is disabled: the keyboard goes to the first row left to decide.
    private void OnApplied(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        var next = ChangedList.GetVisualDescendants().OfType<Border>()
            .FirstOrDefault(border => border.Classes.Contains("Row") && border.DataContext is ComparisonRowViewModel row && (row.IsDecidable || row.DecidableChips.Any()));
        if (next is not null)
        {
            next.Focus(NavigationMethod.Directional);
            next.BringIntoView();
        }
        else
        {
            CloseButton.Focus(NavigationMethod.Directional);
        }
    });

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || DataContext is not RunComparisonViewModel model)
        {
            return;
        }

        e.Handled = HandleKey(model, e.Source as Control, e.Key, e.PhysicalKey, e.KeyModifiers);
    }

    // Keys on physical positions (D049), so 1/2/3, Shift+A and Shift+K work on every keyboard layout (E08-S06-T02).
    private bool HandleKey(RunComparisonViewModel model, Control? source, Key key, PhysicalKey physical, KeyModifiers modifiers)
    {
        var chip = source is Border { DataContext: ComparisonChip { IsDecidable: true } decidable } ? decidable : null;
        if (modifiers == KeyModifiers.Shift)
        {
            switch (physical)
            {
                case PhysicalKey.A:
                    model.AcceptAllNewCommand.Execute(null);
                    return true;
                case PhysicalKey.K:
                    model.KeepAllCurrentCommand.Execute(null);
                    return true;
            }

            if (key == Key.Enter && chip is not null)
            {
                chip.Decision = false;
                return true;
            }

            return false;
        }

        if (modifiers != KeyModifiers.None)
        {
            return false;
        }

        // The New suggestions queue (E08-S06-T04): S skips, ← and → step between items when no tag chip has the focus.
        if (model.IsQueue && source is not TextBox)
        {
            switch (key)
            {
                case Key.Left when chip is null:
                    ExecuteIfEnabled(model.PreviousItemCommand);
                    return true;
                case Key.Right when chip is null:
                    ExecuteIfEnabled(model.SkipCommand);
                    return true;
            }

            if (physical == PhysicalKey.S)
            {
                ExecuteIfEnabled(model.SkipCommand);
                return true;
            }
        }

        switch (key)
        {
            case Key.Escape:
                model.CloseCommand.Execute(null);
                return true;
            case Key.Up:
                return MoveRow(source, -1);
            case Key.Down:
                return MoveRow(source, 1);
            case Key.Left when chip is not null:
                return MoveChip(source!, -1);
            case Key.Right when chip is not null:
                return MoveChip(source!, 1);
            case Key.Enter when chip is not null:
                chip.Decision = true;
                return true;
            case Key.Enter when source is not (Button or TextBox):
                if (model.ApplyCommand.CanExecute(null))
                {
                    model.ApplyCommand.Execute(null);
                }

                return true;
        }

        var resolution = physical switch
        {
            PhysicalKey.Digit1 or PhysicalKey.NumPad1 => FieldResolution.AcceptNew,
            PhysicalKey.Digit2 or PhysicalKey.NumPad2 => FieldResolution.KeepCurrent,
            PhysicalKey.Digit3 or PhysicalKey.NumPad3 => FieldResolution.RestorePrevious,
            _ => (FieldResolution?)null,
        };
        if (resolution is { } chosen && RowOf(source)?.DataContext is ComparisonRowViewModel row)
        {
            // An option the row doesn't offer is ignored.
            row.Choose(chosen);
            return true;
        }

        return false;
    }

    private static void ExecuteIfEnabled(System.Windows.Input.ICommand command)
    {
        if (command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    private static Border? RowOf(Control? source) =>
        source?.GetSelfAndVisualAncestors().OfType<Border>().FirstOrDefault(border => border.Classes.Contains("Row"));

    // ↑/↓ move between the changed rows, one tab stop each.
    private bool MoveRow(Control? source, int step)
    {
        var rows = ChangedList.GetVisualDescendants().OfType<Border>().Where(border => border.Classes.Contains("Row") && border.IsEffectivelyVisible).ToList();
        if (rows.Count == 0)
        {
            return false;
        }

        var current = RowOf(source) is { } row ? rows.IndexOf(row) : -1;
        var next = current < 0 ? (step > 0 ? 0 : rows.Count - 1) : Math.Clamp(current + step, 0, rows.Count - 1);
        rows[next].Focus(NavigationMethod.Directional);
        rows[next].BringIntoView();
        return true;
    }

    // ←/→ move between the decidable chips of the row (D413).
    private static bool MoveChip(Control source, int step)
    {
        if (RowOf(source) is not { } row)
        {
            return false;
        }

        var chips = row.GetVisualDescendants().OfType<Border>()
            .Where(border => border.DataContext is ComparisonChip { IsDecidable: true } && border.Classes.Contains("Chip") && border.IsEffectivelyVisible)
            .ToList();
        var next = Math.Clamp(chips.IndexOf((Border)source) + step, 0, chips.Count - 1);
        chips[next].Focus(NavigationMethod.Directional);
        return true;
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
