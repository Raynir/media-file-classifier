using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.Dashboard;
using MediaFileClassifier.Ui.ViewModels.Dashboard;

namespace MediaFileClassifier.Ui.Views.Dashboard;

/// <summary>
/// The view of <see cref="DashboardViewModel"/>.
/// </summary>
public sealed partial class DashboardView : UserControl
{
    private const double MediumWidth = 900;
    private const double NarrowWidth = 600;
    private const double SmallWidth = 480;

    private DashboardViewModel? model;
    private Window? window;

    /// <summary>
    /// Initializes a new instance of the <see cref="DashboardView"/> class.
    /// </summary>
    public DashboardView()
    {
        InitializeComponent();
        RowList.AddHandler(KeyDownEvent, OnRowKeyDown);
        AddHandler(Button.ClickEvent, OnClicked, handledEventsToo: true);
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (this.IsAttachedToVisualTree())
        {
            Follow(DataContext as DashboardViewModel);
        }
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        window = TopLevel.GetTopLevel(this) as Window;
        if (window is not null)
        {
            window.PropertyChanged += OnWindowChanged;
        }

        Follow(DataContext as DashboardViewModel);
        Dispatcher.UIThread.Post(
            () =>
            {
                FocusHeading();
                _ = ReturnFocusAsync();
            },
            DispatcherPriority.Loaded);
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Follow(null);
        if (window is not null)
        {
            window.PropertyChanged -= OnWindowChanged;
            window = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    /// <inheritdoc />
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnSizeChanged(e);
        Page.Classes.Set("Medium", e.NewSize.Width < MediumWidth);
        Page.Classes.Set("Narrow", e.NewSize.Width < NarrowWidth);
        Page.Classes.Set("Small", e.NewSize.Width < SmallWidth);
    }

    private void Follow(DashboardViewModel? next)
    {
        if (ReferenceEquals(next, model))
        {
            return;
        }

        if (model is not null)
        {
            model.RowLeaving -= OnRowLeaving;
            model.IsWindowVisible = true;
        }

        model = next;
        if (model is not null)
        {
            model.RowLeaving += OnRowLeaving;
            ShowWindowState();
        }
    }

    private void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty || e.Property == IsVisibleProperty)
        {
            ShowWindowState();
        }
    }

    // A minimised window, or one in the notification area, shows no figures, so none are read.
    private void ShowWindowState()
    {
        if (model is not null)
        {
            model.IsWindowVisible = window is null or { IsVisible: true, WindowState: not WindowState.Minimized };
        }
    }

    private void FocusHeading()
    {
        // The user may be typing in the search box, or went on already.
        if (this.IsAttachedToVisualTree() && IsEffectivelyVisible && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not TextBox)
        {
            if (AddFolderButton.IsEffectivelyVisible)
            {
                AddFolderButton.Focus();
            }
            else
            {
                PageHeading.Focus();
            }
        }
    }

    // Remembered for the way back from the media browser (design section 7).
    private void OnClicked(object? sender, RoutedEventArgs e)
    {
        if (model is null || e.Source is not Visual source)
        {
            return;
        }

        (DateTime? From, DateTime? To)? bar = null;
        foreach (var context in source.GetSelfAndVisualAncestors().OfType<StyledElement>().Select(element => element.DataContext))
        {
            if (context is DateChartBar clicked)
            {
                bar = clicked.Key;
            }
            else if (context is DashboardElement element)
            {
                var row = element is AttentionRow attention ? model.AttentionRows.IndexOf(attention) : -1;
                model.LastClicked = new DashboardOrigin(element.Id, row, bar);
                return;
            }
        }
    }

    // The clicked element, once the figures are there again, unless the focus went on in the meantime.
    private async Task ReturnFocusAsync()
    {
        if (model is not { ReturnTo: { } origin } page)
        {
            return;
        }

        page.ReturnTo = null;
        await page.Loaded;
        Dispatcher.UIThread.Post(
            () =>
            {
                if (ReferenceEquals(page, model) && PageHeading.IsFocused)
                {
                    FindTarget(page, origin)?.Focus(NavigationMethod.Tab);
                }
            },
            DispatcherPriority.Background);
    }

    private Button? FindTarget(DashboardViewModel page, DashboardOrigin origin)
    {
        if (page.Tiles.FirstOrDefault(tile => tile.Id == origin.ElementId) is { } tile)
        {
            return ButtonIn(TileList.ContainerFromItem(tile), button => button.Classes.Contains("Card"));
        }

        if (origin.Row >= 0)
        {
            // A row that is gone gives its place to the next one.
            var index = page.AttentionRows.FirstOrDefault(row => row.Id == origin.ElementId) is { } same
                ? page.AttentionRows.IndexOf(same)
                : Math.Min(origin.Row, page.AttentionRows.Count - 1);
            return index < 0 ? null : ButtonIn(RowList.ContainerFromIndex(index), button => button.Classes.Contains("Row"));
        }

        return ButtonIn(Sections, button => button.DataContext is DateChartBar bar && bar.Key == origin.Bar);
    }

    private static Button? ButtonIn(Visual? visual, Func<Button, bool> wanted) =>
        visual?.GetVisualDescendants().OfType<Button>().FirstOrDefault(wanted);

    // Up and Down move between the rows; a row's own button is reached with Tab.
    private void OnRowKeyDown(object? sender, KeyEventArgs e)
    {
        var step = e.Key switch
        {
            Key.Up => -1,
            Key.Down => 1,
            _ => 0,
        };
        if (step == 0 || e.KeyModifiers != KeyModifiers.None || FocusedRow() is not (>= 0 and var index))
        {
            return;
        }

        e.Handled = true;
        FocusRow(index + step, NavigationMethod.Directional);
    }

    // The focus of a row that goes moves to the next one, or to the one before, or to the heading.
    private void OnRowLeaving(object? sender, AttentionRow row)
    {
        if (model is null || FocusedRow() is not (>= 0 and var index) || !ReferenceEquals(model.AttentionRows[index], row))
        {
            return;
        }

        if (!FocusRow(index + 1, NavigationMethod.Unspecified) && !FocusRow(index - 1, NavigationMethod.Unspecified))
        {
            PageHeading.Focus();
        }
    }

    private int FocusedRow() => TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused
        ? Enumerable.Range(0, RowList.ItemCount).FirstOrDefault(i => RowList.ContainerFromIndex(i) is { } row && (row == focused || row.IsVisualAncestorOf(focused)), -1)
        : -1;

    private bool FocusRow(int index, NavigationMethod method) =>
        RowList.ContainerFromIndex(index)?.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Classes.Contains("Row"))?.Focus(method) == true;
}
