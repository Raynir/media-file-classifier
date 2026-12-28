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
    private Window? window;
    private Vector position;
    private bool hadListFocus;
    private bool isTickingAll;

    /// <summary>
    /// Initializes a new instance of the <see cref="TagsView"/> class.
    /// </summary>
    public TagsView()
    {
        InitializeComponent();
        TagList.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
        TagList.DoubleTapped += OnListDoubleTapped;
        TagList.AddHandler(ContextRequestedEvent, OnListContextRequested);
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
        window = TopLevel.GetTopLevel(this) as Window;
        if (window is not null)
        {
            window.Activated += OnWindowActivated;
        }

        Dispatcher.UIThread.Post(FocusShownTab, DispatcherPriority.Loaded);
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Follow(null);
        if (window is not null)
        {
            window.Activated -= OnWindowActivated;
            window = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    // The settings window can clear the history while the page is behind it.
    private void OnWindowActivated(object? sender, EventArgs e) => model?.RefreshShownChanges();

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
            model.RowFocusRequested -= OnRowFocusRequested;
            model.ChangesFocusRequested -= OnChangesFocusRequested;
        }

        model = next;
        if (model is not null)
        {
            model.RowsRefreshing += OnRowsRefreshing;
            model.RowsRefreshed += OnRowsRefreshed;
            model.PropertyChanged += OnModelChanged;
            model.RowFocusRequested += OnRowFocusRequested;
            model.ChangesFocusRequested += OnChangesFocusRequested;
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

    private void OnRowsRefreshing(object? sender, EventArgs e)
    {
        position = Scroller?.Offset ?? default;
        hadListFocus = TagList.IsKeyboardFocusWithin;
    }

    private void OnRowsRefreshed(object? sender, EventArgs e)
    {
        TagList.UpdateLayout();
        if (Scroller is { } scroller)
        {
            scroller.Offset = position;
        }

        if (hadListFocus && model?.CurrentRow is { } row && IndexOf(row) is var index and >= 0)
        {
            TagList.UpdateLayout();
            TagList.ContainerFromIndex(index)?.Focus(NavigationMethod.Tab);
        }
    }

    private void OnRowFocusRequested(object? sender, EventArgs e)
    {
        if (model?.CurrentRow is { } row && IndexOf(row) is var index and >= 0)
        {
            TagList.ScrollIntoView(index);
            TagList.UpdateLayout();
            TagList.ContainerFromIndex(index)?.Focus(NavigationMethod.Tab);
        }
    }

    // A right click opens the row's menu, as the ⋯ button does.
    private void OnListContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Source is StyledElement { DataContext: TagRowViewModel row } source && source is Control control && !row.IsBusy)
        {
            model!.CurrentRow = row;
            OpenMenu(row, control);
            e.Handled = true;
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
        MenuItem Item(string key, System.Windows.Input.ICommand command) => new() { Header = localizer[key], Command = command, CommandParameter = row };
        var menu = new ContextMenu
        {
            ItemsSource = new[]
            {
                Item("Tags_ShowItems", model.ShowItemsCommand),
                Item("Tags_Action_Rename", model.RenameCommand),
                Item("Tags_Action_MergeInto", model.MergeIntoCommand),
                Item("Tags_Action_Delete", model.DeleteCommand),
            },
        };
        menu.Open(target);
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        // The row's own button keeps Space and Enter, and the other keys act on its row.
        var button = (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true);
        if (model is null
            || (button is not null && e.Key is Key.Space or Key.Enter)
            || (button?.DataContext as TagRowViewModel ?? model.CurrentRow) is not { } row)
        {
            return;
        }

        var index = IndexOf(row);
        if (row.IsBusy && e.Key is Key.Space or Key.Enter or Key.F2 or Key.Delete or Key.Apps)
        {
            e.Handled = true;
        }
        else if (e.Key == Key.F2 && model.RenameCommand.CanExecute(row))
        {
            model.RenameCommand.Execute(row);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            // The ticked tags, or the row with the focus when nothing is ticked.
            var target = model.HasSelection ? null : row;
            if (model.DeleteCommand.CanExecute(target))
            {
                model.DeleteCommand.Execute(target);
            }

            e.Handled = true;
        }
        else if (e.Key == Key.Space)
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
            if (model?.SelectedTab == TagPageTab.Rules)
            {
                Tab<TagRulesView>()?.FocusFind();
            }
            else
            {
                FindBox.Focus();
                FindBox.SelectAll();
            }

            e.Handled = true;
        }
    }

    // A tab's content exists only while it is selected.
    private T? Tab<T>()
        where T : Control => this.GetVisualDescendants().OfType<T>().FirstOrDefault();

    // Also used when the page opens: each tab has its own first stop.
    private void FocusShownTab()
    {
        switch (model?.SelectedTab ?? TagPageTab.Tags)
        {
            case TagPageTab.Rules:
                Tab<TagRulesView>()?.FocusFind();
                break;
            case TagPageTab.Changes:
                FocusNewestChange();
                break;
            default:
                FindBox.Focus();
                break;
        }
    }

    private void OnChangesFocusRequested(object? sender, EventArgs e) => Dispatcher.UIThread.Post(FocusNewestChange, DispatcherPriority.Loaded);

    private void FocusNewestChange()
    {
        if (Tab<TagChangesView>()?.FocusNewest() == true || model is null)
        {
            return;
        }

        ChangesTab.Focus(NavigationMethod.Tab);
        if (model.Changes.HasNoChanges)
        {
            return;
        }

        // Still being read: the row takes the focus when it comes, unless the user has moved on.
        var changes = model.Changes;
        void OnRead(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(TagChangesViewModel.HasRows) or nameof(TagChangesViewModel.HasNoChanges))
            {
                changes.PropertyChanged -= OnRead;
                if (ChangesTab.IsKeyboardFocusWithin)
                {
                    Dispatcher.UIThread.Post(() => Tab<TagChangesView>()?.FocusNewest(), DispatcherPriority.Loaded);
                }
            }
        }

        changes.PropertyChanged += OnRead;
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
