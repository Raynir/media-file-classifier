using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Tags;

namespace MediaFileClassifier.Ui.Views.Tags;

/// <summary>
/// The view of <see cref="TagsViewModel"/>.
/// </summary>
public sealed partial class TagsView : UserControl
{
    private const double NarrowWidth = 700;

    private TagsViewModel? model;
    private Vector position;
    private bool isTickingAll;

    /// <summary>
    /// Initializes a new instance of the <see cref="TagsView"/> class.
    /// </summary>
    public TagsView()
    {
        InitializeComponent();
        TagList.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
        TagList.DoubleTapped += OnListDoubleTapped;
        TagList.AddHandler(Button.ClickEvent, OnRowButtonClick);
        TickAllBox.Click += (_, _) => TickAll();
        AddHandler(KeyDownEvent, OnViewKeyDown);
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (this.IsAttachedToVisualTree())
        {
            Follow(DataContext as TagsViewModel);
        }
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Follow(DataContext as TagsViewModel);
        Dispatcher.UIThread.Post(() => FindBox.Focus(), DispatcherPriority.Loaded);
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Follow(null);
        base.OnDetachedFromVisualTree(e);
    }

    /// <inheritdoc />
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Classes.Set("Narrow", e.NewSize.Width < NarrowWidth);
    }

    private ScrollViewer? Scroller => TagList.FindDescendantOfType<ScrollViewer>();

    private void Follow(TagsViewModel? next)
    {
        if (ReferenceEquals(next, model))
        {
            return;
        }

        if (model is not null)
        {
            model.RowsRefreshing -= OnRowsRefreshing;
            model.RowsRefreshed -= OnRowsRefreshed;
            model.PropertyChanged -= OnModelChanged;
        }

        model = next;
        if (model is not null)
        {
            model.RowsRefreshing += OnRowsRefreshing;
            model.RowsRefreshed += OnRowsRefreshed;
            model.PropertyChanged += OnModelChanged;
            UpdateTickAll();
        }
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TagsViewModel.Rows) or nameof(TagsViewModel.SelectionText))
        {
            UpdateTickAll();
        }
    }

    private void UpdateTickAll()
    {
        if (model is null || isTickingAll)
        {
            return;
        }

        var count = model.Rows.Count(row => row.IsTicked);
        TickAllBox.IsChecked = count == 0 ? false : count == model.Rows.Count ? true : null;
    }

    private void TickAll()
    {
        if (model is null)
        {
            return;
        }

        isTickingAll = true;
        model.TickShown(TickAllBox.IsChecked == true);
        isTickingAll = false;
        UpdateTickAll();
    }

    private void OnRowsRefreshing(object? sender, EventArgs e) => position = Scroller?.Offset ?? default;

    private void OnRowsRefreshed(object? sender, EventArgs e)
    {
        TagList.UpdateLayout();
        if (Scroller is { } scroller)
        {
            scroller.Offset = position;
        }
    }

    private void OnListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is null
            && source.FindAncestorOfType<CheckBox>(includeSelf: true) is null
            && (source as StyledElement)?.DataContext is TagRowViewModel row)
        {
            model?.ShowItems(row);
        }
    }

    private void OnRowButtonClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is Button button && button.Classes.Contains("MoreButton") && button.DataContext is TagRowViewModel row)
        {
            OpenMenu(row, button);
        }
    }

    private void OpenMenu(TagRowViewModel row, Control target)
    {
        if (model is null)
        {
            return;
        }

        var localizer = Localizer.Current;
        var menu = new ContextMenu
        {
            ItemsSource = new[] { new MenuItem { Header = localizer["Tags_ShowItems"], Command = model.ShowItemsCommand, CommandParameter = row } },
        };
        menu.Open(target);
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (model is null || model.CurrentRow is not { } row)
        {
            return;
        }

        var index = IndexOf(row);
        if (e.Key == Key.Space)
        {
            row.IsTicked = !row.IsTicked;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            model.ShowItems(row);
            e.Handled = true;
        }
        else if (e.Key == Key.A && e.KeyModifiers == KeyModifiers.Control)
        {
            model.TickShown(true);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && model.HasSelection)
        {
            model.ClearSelection();
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.Shift && e.Key is Key.Up or Key.Down && index >= 0)
        {
            var next = Math.Clamp(index + (e.Key == Key.Down ? 1 : -1), 0, model.Rows.Count - 1);
            row.IsTicked = true;
            model.Rows[next].IsTicked = true;
            model.CurrentRow = model.Rows[next];
            TagList.ScrollIntoView(next);
            e.Handled = true;
        }
        else if (e.Key == Key.Apps || (e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift))
        {
            if (TagList.ContainerFromIndex(index) is { } container)
            {
                OpenMenu(row, container);
                e.Handled = true;
            }
        }
    }

    private void OnViewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            FindBox.Focus();
            FindBox.SelectAll();
            e.Handled = true;
        }
    }

    private int IndexOf(TagRowViewModel row)
    {
        for (var index = 0; index < model!.Rows.Count; index++)
        {
            if (ReferenceEquals(model.Rows[index], row))
            {
                return index;
            }
        }

        return -1;
    }
}
