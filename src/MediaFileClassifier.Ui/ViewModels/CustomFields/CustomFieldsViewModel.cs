using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.CustomFields;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.CustomFields.CheckCustomFieldType;
using MediaFileClassifier.UseCases.CustomFields.GetCustomFields;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.Metadata.History.Pruning;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.CustomFields;

/// <summary>
/// The custom fields dialog of the open library: the list of fields and the one being edited.
/// </summary>
public sealed partial class CustomFieldsViewModel : ViewModelBase
{
    private readonly ISender sender;
    private readonly Localizer localizer;
    private readonly ICustomFieldDialogs dialogs;
    private readonly INotificationService? notifications;
    private readonly PackageImports? imports;
    private readonly ILogger logger;
    private CustomFieldsView? view;
    private string undoForText = string.Empty;
    private bool isSelecting;

    /// <summary>
    /// Initializes a new instance of the <see cref="CustomFieldsViewModel"/> class.
    /// </summary>
    /// <param name="sender">Sends the use cases.</param>
    /// <param name="localizer">The localizer.</param>
    /// <param name="dialogs">The questions.</param>
    /// <param name="session">The open library.</param>
    /// <param name="notifications">Takes the last Undo over when the dialog closes.</param>
    /// <param name="imports">The running import, which blocks changes.</param>
    /// <param name="logger">The logger.</param>
    public CustomFieldsViewModel(
        ISender sender,
        Localizer localizer,
        ICustomFieldDialogs dialogs,
        ILibrarySession? session = null,
        INotificationService? notifications = null,
        PackageImports? imports = null,
        ILogger<CustomFieldsViewModel>? logger = null)
    {
        this.sender = sender;
        this.localizer = localizer;
        this.dialogs = dialogs;
        this.notifications = notifications;
        this.imports = imports;
        this.logger = logger ?? NullLogger<CustomFieldsViewModel>.Instance;
        BelongText = localizer.Format("CustomFields_Belong", session?.Current?.Library.Name ?? string.Empty);
        DeletedHeader = localizer.Format("CustomFields_Deleted", 0);
        IsImportRunning = imports?.Progress is not null;
        if (imports is not null)
        {
            imports.Changed += OnImportChanged;
        }
    }

    /// <summary>
    /// Raised when the dialog should close.
    /// </summary>
    public event EventHandler? CloseRequested;

    /// <summary>
    /// Raised when the name box should take the focus.
    /// </summary>
    public event EventHandler? FocusNameRequested;

    /// <summary>
    /// Gets which library the fields belong to.
    /// </summary>
    public string BelongText { get; }

    /// <summary>
    /// Gets the fields in their order.
    /// </summary>
    public ObservableCollection<CustomFieldRow> Fields { get; } = [];

    /// <summary>
    /// Gets the deleted fields that can come back.
    /// </summary>
    public ObservableCollection<DeletedCustomFieldRow> Deleted { get; } = [];

    /// <summary>
    /// Gets the items to show once the dialog is closed, with the chip's label.
    /// </summary>
    public (IReadOnlyList<Id<MediaItem>> Ids, string Label)? ItemsToShow { get; private set; }

    /// <summary>
    /// Gets or sets the field selected in the list.
    /// </summary>
    [ObservableProperty]
    public partial CustomFieldRow? SelectedRow { get; set; }

    /// <summary>
    /// Gets or sets the right side.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteFieldCommand))]
    public partial CustomFieldEditorViewModel? Editor { get; set; }

    /// <summary>
    /// Gets a value indicating whether there is no field and none is being added.
    /// </summary>
    public bool IsEmpty => view is not null && Fields.Count == 0 && Editor is null;

    /// <summary>
    /// Gets the heading of "Recently deleted".
    /// </summary>
    [ObservableProperty]
    public partial string DeletedHeader { get; set; }

    /// <summary>
    /// Gets a value indicating whether there is anything under "Recently deleted".
    /// </summary>
    public bool HasDeleted => Deleted.Count > 0;

    /// <summary>
    /// Gets why no field can be added, if so.
    /// </summary>
    public string? LimitText => Fields.Count >= CustomFieldLimits.Fields ? localizer.Format("CustomFields_Error_TooManyFields", CustomFieldLimits.Fields) : null;

    /// <summary>
    /// Gets or sets a value indicating whether an import runs, which makes the dialog read-only.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChange))]
    [NotifyPropertyChangedFor(nameof(ImportText))]
    public partial bool IsImportRunning { get; set; }

    /// <summary>
    /// Gets why the dialog is read-only, if so.
    /// </summary>
    public string? ImportText => IsImportRunning ? localizer.Get("CustomFields_Error_ImportRunning") : null;

    /// <summary>
    /// Gets a value indicating whether fields can be changed now.
    /// </summary>
    public bool CanChange => !IsImportRunning && !IsBusy;

    /// <summary>
    /// Gets what a screen reader announces after a move.
    /// </summary>
    [ObservableProperty]
    public partial string? Announcement { get; set; }

    /// <summary>
    /// Reads the fields.
    /// </summary>
    /// <returns>A task.</returns>
    public async Task LoadAsync()
    {
        await ReadUndoForAsync();
        if (await ReadAsync())
        {
            Open(view!.Fields.Count > 0 ? view.Fields[0].Field.Id : null);
        }
    }

    /// <summary>
    /// Asks about unsaved changes before the dialog closes.
    /// </summary>
    /// <returns>Whether it may close.</returns>
    public async Task<bool> CanCloseAsync() => !IsBusy && await LeaveEditorAsync();

    /// <summary>
    /// Moves a field to another place in the order.
    /// </summary>
    /// <param name="row">The field.</param>
    /// <param name="index">The new place.</param>
    /// <returns>A task.</returns>
    public async Task MoveFieldAsync(CustomFieldRow row, int index)
    {
        ArgumentNullException.ThrowIfNull(row);

        var from = Fields.IndexOf(row);
        if (!CanChange || from < 0 || index < 0 || index >= Fields.Count || index == from)
        {
            return;
        }

        var order = Fields.Select(field => field.Id).ToList();
        order.RemoveAt(from);
        order.Insert(index, row.Id);
        var result = await RunAsync((_, token) => sender.Send(new UseCases.CustomFields.ReorderCustomFields.ReorderCustomFieldsCommand(order), token), "CustomFields_Working");
        if (result is { Error: null } && await ReadAsync())
        {
            Select(row.Id);
            Announcement = localizer.Format("CustomFields_Moved", row.Name, index + 1, Fields.Count);
        }
    }

    /// <summary>
    /// Moves a choice of the edited field.
    /// </summary>
    /// <param name="row">The choice.</param>
    /// <param name="index">The new place.</param>
    public void MoveChoice(CustomFieldChoiceRow row, int index)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (CanChange && Editor?.MoveChoice(row, index) == true)
        {
            Announcement = localizer.Format("CustomFields_Moved", row.Name, index + 1, Editor.Choices.Count);
        }
    }

    private async Task ReadUndoForAsync()
    {
        try
        {
            if (await Task.Run(() => sender.Send(new GetHistorySettingsQuery())) is { } settings)
            {
                undoForText = localizer.Get($"CustomFields_UndoFor_{settings.Retention}");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogReadFailed(logger, ex);
        }
    }

    private async Task<bool> ReadAsync()
    {
        try
        {
            view = await Task.Run(() => sender.Send(new GetCustomFieldsQuery(IncludeUsage: true)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogReadFailed(logger, ex);
            ErrorText = localizer.Get("CustomFields_LoadFailed");
            return false;
        }

        isSelecting = true;
        SelectedRow = null;
        Fields.Clear();
        for (var index = 0; index < view.Fields.Count; index++)
        {
            var field = view.Fields[index].Field;
            var count = view.Usage.Fields.TryGetValue(field.Id, out var used) ? used : 0;
            var type = CustomFieldTexts.Type(localizer, field.Type);
            var items = localizer.Format(count == 1 ? "CustomFields_ItemsWithValue_One" : "CustomFields_ItemsWithValue_Other", count);
            var spoken = localizer.Format("CustomFields_FieldRow", field.Name, type, items, index + 1, view.Fields.Count);
            Fields.Add(new CustomFieldRow(field.Id, field.Name, type, count == 0 ? "–" : count.ToString("N0", CultureInfo.CurrentCulture), spoken));
        }

        isSelecting = false;
        Deleted.Clear();
        foreach (var deleted in view.Deleted)
        {
            var values = localizer.Format(deleted.ItemCount == 1 ? "CustomFields_Values_One" : "CustomFields_Values_Other", deleted.ItemCount);
            var day = deleted.Field.DeletedAt is { } at
                ? at.LocalDateTime.Date == DateTime.Today ? localizer.Get("CustomFields_Today") : at.LocalDateTime.ToShortDateString()
                : string.Empty;
            var text = localizer.Format("CustomFields_DeletedRow", deleted.Field.Name, CustomFieldTexts.Type(localizer, deleted.Field.Type), values, day);
            Deleted.Add(new DeletedCustomFieldRow(deleted.Field.Id, deleted.Field.Name, deleted.OperationId, text));
        }

        DeletedHeader = localizer.Format("CustomFields_Deleted", Deleted.Count);
        OnPropertyChanged(nameof(HasDeleted));
        OnPropertyChanged(nameof(LimitText));
        OnPropertyChanged(nameof(IsEmpty));
        AddFieldCommand.NotifyCanExecuteChanged();
        return true;
    }

    private void Select(Id<CustomField>? id)
    {
        isSelecting = true;
        SelectedRow = Fields.FirstOrDefault(row => row.Id == id);
        isSelecting = false;
    }

    private void Open(Id<CustomField>? id)
    {
        Select(id);
        SetEditor(view?.Fields.FirstOrDefault(field => field.Field.Id == id) is { } definition
            ? new CustomFieldEditorViewModel(localizer, definition, view.Usage)
            : null);
    }

    private void SetEditor(CustomFieldEditorViewModel? editor)
    {
        if (Editor is { } old)
        {
            old.PropertyChanged -= OnEditorChanged;
        }

        if (editor is not null)
        {
            editor.PropertyChanged += OnEditorChanged;
        }

        Editor = editor;
    }

    private void OnEditorChanged(object? source, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CustomFieldEditorViewModel.SelectedType) && source is CustomFieldEditorViewModel editor)
        {
            _ = CheckTypeAsync(editor);
        }
        else if (e.PropertyName == nameof(CustomFieldEditorViewModel.IsTypeBlocked))
        {
            SaveCommand.NotifyCanExecuteChanged();
        }
    }

    private async Task CheckTypeAsync(CustomFieldEditorViewModel editor)
    {
        var type = editor.SelectedType.Type;
        editor.TypeCheckText = null;
        editor.NotFitting = null;
        editor.IsTypeBlocked = false;
        if (editor.Original is not { } original || original.Field.Type == type)
        {
            return;
        }

        editor.IsTypeBlocked = true;
        try
        {
            var check = await Task.Run(() => sender.Send(new CheckCustomFieldTypeQuery(original.Field.Id, type)));
            if (editor.SelectedType.Type == type)
            {
                Describe(editor, check, type);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogReadFailed(logger, ex);
            editor.TypeCheckText = localizer.Get("CustomFields_LoadFailed");
        }
    }

    private void Describe(CustomFieldEditorViewModel editor, Infrastructure.Abstractions.Repositories.CustomFieldTypeCheck check, CustomFieldType type)
    {
        editor.NotFitting = check;
        editor.IsTypeBlocked = check.NotFitting.Count > 0 || (type == CustomFieldType.Choice && check.HasTooManyChoices);
        editor.TypeCheckText = check switch
        {
            _ when type == CustomFieldType.Choice && check.HasTooManyChoices =>
                localizer.Format("CustomFields_TooManyValues", check.ChoiceCount, CustomFieldLimits.Choices),
            { NotFitting.Count: 1 } => localizer.Format($"CustomFields_NoFit_{type}_One", check.ValueCount),
            { NotFitting.Count: > 0 } => localizer.Format($"CustomFields_NoFit_{type}", check.NotFitting.Count, check.ValueCount),
            { ValueCount: 1 } => localizer.Get("CustomFields_Fits_One"),
            { ValueCount: > 1 } => localizer.Format("CustomFields_Fits", check.ValueCount),
            _ => null,
        };
    }

    private async Task<bool> LeaveEditorAsync()
    {
        if (Editor is not { IsDirty: true } editor)
        {
            return true;
        }

        var name = editor.Original?.Field.Name ?? (editor.Name.Trim() is { Length: > 0 } typed ? typed : localizer.Get("CustomFields_AddField"));
        return await dialogs.AskUnsavedAsync(name) switch
        {
            UnsavedChangesChoice.Save => await SaveEditorAsync(),
            UnsavedChangesChoice.Discard => true,
            _ => false,
        };
    }

    private async Task SwitchAsync(CustomFieldRow row)
    {
        if (row.Id == Editor?.FieldId)
        {
            return;
        }

        if (await LeaveEditorAsync())
        {
            Open(row.Id);
        }
        else
        {
            Select(Editor?.FieldId);
        }
    }

    partial void OnSelectedRowChanged(CustomFieldRow? value)
    {
        if (!isSelecting && value is not null)
        {
            _ = SwitchAsync(value);
        }
    }

    private void OnImportChanged(object? source, EventArgs e) => UiDispatch.Post(() => IsImportRunning = imports?.Progress is not null);

    partial void OnIsImportRunningChanged(bool value) => NotifyCanChange();

    private void NotifyCanChange()
    {
        OnPropertyChanged(nameof(CanChange));
        AddFieldCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        DeleteFieldCommand.NotifyCanExecuteChanged();
        DeleteChoiceCommand.NotifyCanExecuteChanged();
        UndoCommand.NotifyCanExecuteChanged();
        UndoDeletedCommand.NotifyCanExecuteChanged();
    }

    private bool CanAdd() => CanChange && view is not null && Fields.Count < CustomFieldLimits.Fields;

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private async Task AddFieldAsync()
    {
        if (!await LeaveEditorAsync())
        {
            return;
        }

        Select(null);
        SetEditor(new CustomFieldEditorViewModel(localizer, null, view!.Usage));
        FocusNameRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Revert()
    {
        if (Editor is { } editor)
        {
            Open(editor.FieldId ?? (view?.Fields.Count > 0 ? view.Fields[0].Field.Id : null));
        }
    }

    [RelayCommand]
    private async Task ShowItemsAsync()
    {
        if (Editor is not { Original: { } original, NotFitting: { NotFitting.Count: > 0 } check } editor)
        {
            return;
        }

        var list = (check.NotFitting, localizer.Format("CustomFields_ItemsChip", original.Field.Name, editor.SelectedType.Name));

        // The type change can't be saved, so it is dropped without a question; other unsaved changes still ask.
        editor.SelectedType = editor.Types.First(option => option.Type == original.Field.Type);
        if (!await LeaveEditorAsync())
        {
            return;
        }

        // After Discard the editor still holds the changes, and closing the window would ask about them again.
        Revert();
        ItemsToShow = list;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't read the custom fields")]
    private static partial void LogReadFailed(ILogger logger, Exception exception);
}
