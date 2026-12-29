using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.CustomFields;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.CustomFields;
using MediaFileClassifier.UseCases.CustomFields.CreateCustomField;
using MediaFileClassifier.UseCases.CustomFields.DeleteCustomField;
using MediaFileClassifier.UseCases.CustomFields.DeleteCustomFieldChoice;
using MediaFileClassifier.UseCases.CustomFields.GetCustomFieldSearches;
using MediaFileClassifier.UseCases.CustomFields.UndoCustomFieldOperation;
using MediaFileClassifier.UseCases.CustomFields.UpdateCustomField;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.ViewModels.CustomFields;

/// <content>
/// The changes: saving, deleting and undoing, with their progress.
/// </content>
public sealed partial class CustomFieldsViewModel
{
    private CancellationTokenSource? running;

    // What the notice's Undo takes back, and the line to show once it did.
    private (Id<MetadataOperation> Id, string Done)? undo;

    /// <summary>
    /// Gets or sets a value indicating whether a change runs.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChange))]
    public partial bool IsBusy { get; set; }

    /// <summary>
    /// Gets or sets how far the running change is.
    /// </summary>
    [ObservableProperty]
    public partial string? ProgressText { get; set; }

    /// <summary>
    /// Gets or sets what was last done.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUndo))]
    public partial string? NoticeText { get; set; }

    /// <summary>
    /// Gets or sets why the last change failed.
    /// </summary>
    [ObservableProperty]
    public partial string? ErrorText { get; set; }

    /// <summary>
    /// Gets a value indicating whether the notice offers Undo.
    /// </summary>
    public bool CanUndo => NoticeText is not null && undo is not null;

    /// <summary>
    /// Lets go of the import's events, and keeps the last Undo at hand as a toast.
    /// </summary>
    public void Closed()
    {
        if (imports is not null)
        {
            imports.Changed -= OnImportChanged;
        }

        if (NoticeText is { } text && undo is { } last && notifications is not null)
        {
            var action = new NotificationAction(localizer.Get("CustomFields_Undo"), () => UndoFromToastAsync(last.Id, last.Done));
            notifications.Notify(new Notification(text, NotificationSeverity.Info, action) { AlwaysShow = true });
        }
    }

    partial void OnIsBusyChanged(bool value) => NotifyCanChange();

    private async Task UndoFromToastAsync(Id<MetadataOperation> operation, string done)
    {
        try
        {
            var result = await Task.Run(() => sender.Send(new UndoCustomFieldOperationCommand(operation)));
            if (result.Error is { } error)
            {
                notifications!.Warning(CustomFieldTexts.Error(localizer, error, result.Name, result.Limit));
            }
            else
            {
                notifications!.Notify(new Notification(Join(done, result.SkippedItems), NotificationSeverity.Success));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogChangeFailed(logger, ex);
            notifications!.Warning(localizer.Get("CustomFields_Failed"));
        }
    }

    private string Join(string done, int skipped) => skipped == 0
        ? done
        : done + " " + localizer.Format(skipped == 1 ? "CustomFields_Skipped_One" : "CustomFields_Skipped_Other", skipped);

    private void Notice(string? text, (Id<MetadataOperation> Id, string Done)? offer)
    {
        undo = offer;
        NoticeText = text;
        OnPropertyChanged(nameof(CanUndo));
        UndoCommand.NotifyCanExecuteChanged();
    }

    // Runs one change, with progress and Cancel. Null when it was cancelled or failed.
    private async Task<CustomFieldResult?> RunAsync(Func<IProgress<CustomFieldProgress>, CancellationToken, Task<CustomFieldResult>> change, string progressKey)
    {
        using var source = new CancellationTokenSource();
        running = source;
        ErrorText = null;
        ProgressText = localizer.Get("CustomFields_Working");
        IsBusy = true;
        var progress = new Progress<CustomFieldProgress>(report =>
        {
            if (running == source)
            {
                ProgressText = localizer.Format(progressKey, report.Done, report.Total);
            }
        });
        try
        {
            var result = await Task.Run(() => change(progress, source.Token), source.Token);
            if (result.Error == CustomFieldErrorCode.ImportRunning)
            {
                IsImportRunning = true;
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            // Cancelling puts everything back.
            return null;
        }
        catch (Exception ex)
        {
            LogChangeFailed(logger, ex);
            ErrorText = localizer.Get("CustomFields_Failed");
            return null;
        }
        finally
        {
            running = null;
            ProgressText = null;
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void CancelChange() => running?.Cancel();

    private bool CanSave() => CanChange && Editor is { IsTypeBlocked: false };

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync() => await SaveEditorAsync();

    private async Task<bool> SaveEditorAsync()
    {
        if (Editor is not { } editor)
        {
            return true;
        }

        if (!CanChange || editor.IsTypeBlocked)
        {
            return false;
        }

        editor.ClearErrors();
        foreach (var row in editor.Choices.Where(row => row.IsRenaming).ToList())
        {
            editor.CommitRename(row);
        }

        // Before adding the typed choice, which would forget why a rename was refused.
        if (editor.ChoiceError is not null)
        {
            return false;
        }

        if (editor.ShowChoices)
        {
            editor.AddChoice();
        }

        if (editor.ChoiceError is not null)
        {
            return false;
        }

        var name = editor.Name.Trim();
        if (name != editor.Original?.Field.Name && CustomFieldTexts.IsBuiltInLabel(localizer, name))
        {
            editor.ShowError(CustomFieldErrorCode.NameBuiltIn, name, null);
            return false;
        }

        var type = editor.SelectedType.Type;
        var unit = editor.ShowUnit ? editor.Unit : null;
        var result = editor.Original is { } original
            ? await RunAsync(
                (progress, token) => sender.Send(
                    new UpdateCustomFieldCommand(
                        new CustomFieldUpdate(
                            original.Field.Id,
                            name,
                            type,
                            unit,
                            editor.ShowChoices ? [.. editor.Choices.Select(choice => new CustomFieldChoiceUpdate(choice.Id, choice.Name))] : []),
                        progress),
                    token),
                "CustomFields_Converting")
            : await RunAsync(
                (_, token) => sender.Send(new CreateCustomFieldCommand(name, type, unit, editor.ShowChoices ? [.. editor.Choices.Select(choice => choice.Name)] : null), token),
                "CustomFields_Working");
        if (result is null)
        {
            return false;
        }

        if (result.Error is { } error)
        {
            if (error == CustomFieldErrorCode.DoesNotFit && result.Check is { } check)
            {
                Describe(editor, check, type);
            }
            else if (!editor.ShowError(error, result.Name, result.Limit))
            {
                await FailAsync(error, result);
            }

            return false;
        }

        if (result.OperationId is { } operation)
        {
            var typeName = CustomFieldTexts.Type(localizer, type);
            var before = CustomFieldTexts.Type(localizer, editor.Original!.Field.Type);
            Notice(localizer.Format("CustomFields_TypeChanged", name, typeName), (operation, localizer.Format("CustomFields_TypeUndone", name, before)));
        }

        var saved = result.FieldId ?? editor.FieldId;
        SetEditor(null);
        if (await ReadAsync())
        {
            Open(saved);
        }

        return true;
    }

    private async Task FailAsync(CustomFieldErrorCode error, CustomFieldResult result)
    {
        ErrorText = CustomFieldTexts.Error(localizer, error, result.Name, result.Limit);
        if (error == CustomFieldErrorCode.NotFound)
        {
            var id = Editor?.FieldId;
            SetEditor(null);
            if (await ReadAsync())
            {
                Open(Fields.Any(row => row.Id == id) ? id : Fields.FirstOrDefault()?.Id);
            }
        }
    }

    private bool CanDeleteField() => CanChange && Editor is { IsNew: false };

    [RelayCommand(CanExecute = nameof(CanDeleteField))]
    private async Task DeleteFieldAsync()
    {
        if (Editor?.Original?.Field is not { } field || view is null)
        {
            return;
        }

        if (view.Usage.Fields.TryGetValue(field.Id, out var count) && count > 0
            && !await dialogs.ConfirmAsync(new DeleteFieldQuestionViewModel(
                localizer.Format("CustomFields_DeleteFieldTitle", field.Name),
                localizer.Format(count == 1 ? "CustomFields_DeleteFieldValues_One" : "CustomFields_DeleteFieldValues_Other", count),
                undoForText,
                await UsedInSearchesAsync(field.Id))))
        {
            return;
        }

        var index = Fields.ToList().FindIndex(row => row.Id == field.Id);
        var result = await RunAsync((progress, token) => sender.Send(new DeleteCustomFieldCommand(field.Id, progress), token), "CustomFields_Deleting");
        if (result is null)
        {
            return;
        }

        if (result.Error is { } error)
        {
            await FailAsync(error, result);
            return;
        }

        Notice(
            localizer.Format("CustomFields_FieldDeleted", field.Name),
            result.OperationId is { } operation ? (operation, localizer.Format("CustomFields_FieldRestored", field.Name)) : null);
        SetEditor(null);
        if (await ReadAsync())
        {
            Open(Fields.Count > 0 ? Fields[Math.Clamp(index, 0, Fields.Count - 1)].Id : null);
        }
    }

    // Which saved searches lose a filter with the field. Without an answer the question still comes.
    private async Task<string?> UsedInSearchesAsync(Id<CustomField> field)
    {
        try
        {
            var names = await sender.Send(new GetCustomFieldSearchesQuery(field));
            return names.Count == 0
                ? null
                : localizer.Format(names.Count == 1 ? "CustomFields_UsedInSearches_One" : "CustomFields_UsedInSearches_Other", names.Count, string.Join(", ", names));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    private bool CanDeleteChoice(CustomFieldChoiceRow? row) => CanChange;

    [RelayCommand(CanExecute = nameof(CanDeleteChoice))]
    private async Task DeleteChoiceAsync(CustomFieldChoiceRow? row)
    {
        if (row is null || Editor is not { } editor || !editor.Choices.Contains(row))
        {
            return;
        }

        editor.ChoiceError = null;
        if (row.Id is not { } choice || editor.Original is not { } original)
        {
            editor.Choices.Remove(row);
            return;
        }

        Id<CustomFieldChoice>? replacement = null;
        if (row.Count > 0)
        {
            var saved = original.Choices.FirstOrDefault(other => other.Id == choice)?.Name ?? row.Name;
            var question = new DeleteChoiceQuestionViewModel(
                localizer.Format("CustomFields_DeleteChoiceTitle", saved),
                localizer.Format(row.Count == 1 ? "CustomFields_ChoiceUsed_One" : "CustomFields_ChoiceUsed_Other", row.Count),
                [.. editor.Choices.Where(other => other != row && other.Id is not null).Select(other => new ReplacementChoice(other.Id!.Value, other.Name))]);
            if (!await dialogs.ConfirmAsync(question))
            {
                return;
            }

            replacement = question.ReplacementId;
        }

        var result = await RunAsync((progress, token) => sender.Send(new DeleteCustomFieldChoiceCommand(choice, replacement, progress), token), "CustomFields_Deleting");
        if (result is null)
        {
            return;
        }

        if (result.Error is { } error)
        {
            await FailAsync(error, result);
            return;
        }

        Notice(
            localizer.Format("CustomFields_ChoiceDeleted", row.Name),
            result.OperationId is { } operation ? (operation, localizer.Format("CustomFields_ChoiceRestored", row.Name)) : null);
        await RefreshEditorAsync(editor);
    }

    // Reads the fields again and lays what is staged in the editor over what is saved now.
    private async Task RefreshEditorAsync(CustomFieldEditorViewModel editor)
    {
        if (!await ReadAsync())
        {
            return;
        }

        if (view!.Fields.FirstOrDefault(field => field.Field.Id == editor.FieldId) is { } definition)
        {
            editor.Rebase(definition, view.Usage);

            // The values or the saved type may have changed under a type change that isn't saved.
            _ = CheckTypeAsync(editor);
            Select(editor.FieldId);
        }
    }

    private bool CanUndoLast() => CanChange && undo is not null;

    [RelayCommand(CanExecute = nameof(CanUndoLast))]
    private async Task UndoAsync()
    {
        if (undo is { } last)
        {
            await UndoOperationAsync(last.Id, last.Done);
        }
    }

    private bool CanUndoDeleted(DeletedCustomFieldRow? row) => CanChange;

    [RelayCommand(CanExecute = nameof(CanUndoDeleted))]
    private async Task UndoDeletedAsync(DeletedCustomFieldRow? row)
    {
        if (row is not null)
        {
            // The name may be taken by now, so the line is worded from the field that came back.
            await UndoOperationAsync(row.OperationId, null, row.FieldId);
        }
    }

    private async Task UndoOperationAsync(Id<MetadataOperation> operation, string? done, Id<CustomField>? restored = null)
    {
        var result = await RunAsync((progress, token) => sender.Send(new UndoCustomFieldOperationCommand(operation, progress), token), "CustomFields_Restoring");
        if (result is null)
        {
            return;
        }

        if (result.Error is { } error)
        {
            Notice(null, null);
            await FailAsync(error, result);
            return;
        }

        var editor = Editor is { IsDirty: true } dirty ? dirty : null;
        var open = Editor?.FieldId;
        if (editor is not null)
        {
            await RefreshEditorAsync(editor);
        }
        else
        {
            SetEditor(null);
            if (await ReadAsync())
            {
                var id = restored ?? result.FieldId ?? open;
                Open(Fields.Any(row => row.Id == id) ? id : Fields.FirstOrDefault()?.Id);
            }
        }

        var field = restored ?? result.FieldId;
        var name = Fields.FirstOrDefault(row => row.Id == field)?.Name ?? string.Empty;
        Notice(Join(done ?? localizer.Format("CustomFields_FieldRestored", name), result.SkippedItems), null);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A change of a custom field failed")]
    private static partial void LogChangeFailed(ILogger logger, Exception exception);
}
