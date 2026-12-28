using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.ViewModels.CustomFields;

namespace MediaFileClassifier.Ui.Views.CustomFields;

/// <summary>
/// The content of the custom fields dialog (MFC-512): keys and dragging of the two lists, and where the focus goes.
/// </summary>
public partial class CustomFieldsView : UserControl
{
    private static readonly DataFormat<string> DragFormat = DataFormat.CreateStringApplicationFormat("mfc-custom-field-row");

    private CustomFieldsViewModel? subscribed;
    private object? dragged;

    /// <summary>
    /// Initializes a new instance of the <see cref="CustomFieldsView"/> class.
    /// </summary>
    public CustomFieldsView()
    {
        InitializeComponent();

        AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnHandlePressed, RoutingStrategies.Tunnel);
        AddHandler(LostFocusEvent, OnFocusLost);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        DragDrop.SetAllowDrop(this, true);
        DataContextChanged += (_, _) => Subscribe();
        Loaded += (_, _) => FocusFirst();
    }

    private void Subscribe()
    {
        if (subscribed is not null)
        {
            subscribed.FocusNameRequested -= OnFocusNameRequested;
        }

        subscribed = DataContext as CustomFieldsViewModel;
        if (subscribed is not null)
        {
            subscribed.FocusNameRequested += OnFocusNameRequested;
        }
    }

    // The dialog opens on the first field, or on Add field when there is none.
    private void FocusFirst() => Dispatcher.UIThread.Post(
        () =>
        {
            if (subscribed is { IsEmpty: true })
            {
                EmptyAddButton.Focus(NavigationMethod.Tab);
            }
            else if (FieldList.ContainerFromIndex(Math.Max(0, FieldList.SelectedIndex)) is { } first)
            {
                first.Focus(NavigationMethod.Tab);
            }
        },
        DispatcherPriority.Background);

    private void OnFocusNameRequested(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() => NameBox.Focus(NavigationMethod.Tab), DispatcherPriority.Background);

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not CustomFieldsViewModel viewModel || e.Source is not Control source)
        {
            return;
        }

        if (source is TextBox { DataContext: CustomFieldChoiceRow renaming } box && box.Classes.Contains("Rename"))
        {
            if (e.Key == Key.Enter)
            {
                viewModel.Editor?.CommitRename(renaming);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                viewModel.Editor?.CancelRename(renaming);
                e.Handled = true;
            }

            return;
        }

        if (source.FindAncestorOfType<ListBox>(includeSelf: true) is not { } list)
        {
            return;
        }

        var item = source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext ?? list.SelectedItem;
        var step = e.Key == Key.Up ? -1 : e.Key == Key.Down ? 1 : 0;
        if (list == FieldList && item is CustomFieldRow field)
        {
            if (step != 0 && e.KeyModifiers == KeyModifiers.Alt)
            {
                e.Handled = true;
                _ = MoveFieldAsync(viewModel, field.Id, step);
            }
            else if (e.Key == Key.Delete && viewModel.DeleteFieldCommand.CanExecute(null) && viewModel.Editor?.FieldId == field.Id)
            {
                e.Handled = true;
                viewModel.DeleteFieldCommand.Execute(null);
            }
        }
        else if (list == ChoiceList && item is CustomFieldChoiceRow choice && viewModel.Editor is { } editor)
        {
            if (step != 0 && e.KeyModifiers == KeyModifiers.Alt)
            {
                e.Handled = true;
                viewModel.MoveChoice(choice, editor.Choices.IndexOf(choice) + step);
                FocusItem(ChoiceList, choice);
            }
            else if (e.Key == Key.F2)
            {
                e.Handled = true;
                editor.BeginRename(choice);
                Dispatcher.UIThread.Post(
                    () => ChoiceList.ContainerFromItem(choice)?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.Focus(NavigationMethod.Tab),
                    DispatcherPriority.Background);
            }
            else if (e.Key == Key.Delete && viewModel.DeleteChoiceCommand.CanExecute(choice))
            {
                e.Handled = true;
                viewModel.DeleteChoiceCommand.Execute(choice);
            }
        }
    }

    private async Task MoveFieldAsync(CustomFieldsViewModel viewModel, Domain.Identity.Id<Domain.Metadata.CustomFields.CustomField> id, int step)
    {
        if (viewModel.Fields.FirstOrDefault(row => row.Id == id) is { } row)
        {
            await viewModel.MoveFieldAsync(row, viewModel.Fields.IndexOf(row) + step);
            if (viewModel.Fields.FirstOrDefault(other => other.Id == id) is { } moved)
            {
                FocusItem(FieldList, moved);
            }
        }
    }

    private static void FocusItem(ListBox list, object item) =>
        Dispatcher.UIThread.Post(() => list.ContainerFromItem(item)?.Focus(NavigationMethod.Directional), DispatcherPriority.Background);

    private void OnFocusLost(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is TextBox { DataContext: CustomFieldChoiceRow row } box && box.Classes.Contains("Rename") && DataContext is CustomFieldsViewModel viewModel)
        {
            viewModel.Editor?.CommitRename(row);
        }
    }

    private void OnHandlePressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Control source
            && source.FindAncestorOfType<Border>(includeSelf: true) is { } handle && handle.Classes.Contains("DragHandle")
            && handle.DataContext is { } row and (CustomFieldRow or CustomFieldChoiceRow)
            && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _ = DragAsync(e, row);
        }
    }

    private async Task DragAsync(PointerPressedEventArgs trigger, object row)
    {
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(DragFormat, "row"));
        dragged = row;
        try
        {
            await DragDrop.DoDragDropAsync(trigger, data, DragDropEffects.Move);
        }
        finally
        {
            dragged = null;
        }
    }

    private static object? RowAt(DragEventArgs e) =>
        (e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext;

    private void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = dragged is not null && RowAt(e)?.GetType() == dragged.GetType() ? DragDropEffects.Move : DragDropEffects.None;

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not CustomFieldsViewModel viewModel)
        {
            return;
        }

        switch (dragged, RowAt(e))
        {
            case (CustomFieldRow from, CustomFieldRow to):
                _ = viewModel.MoveFieldAsync(from, viewModel.Fields.IndexOf(to));
                break;
            case (CustomFieldChoiceRow from, CustomFieldChoiceRow to) when viewModel.Editor is { } editor:
                viewModel.MoveChoice(from, editor.Choices.IndexOf(to));
                break;
        }
    }
}
