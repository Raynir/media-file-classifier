using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.History;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Import;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Metadata.History.RestoreFromHistory;
using MediaFileClassifier.UseCases.Metadata.UndoOperation;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.ViewModels.Details;

/// <summary>
/// The restore of the History tab: the popup, the restore itself and its Undo.
/// </summary>
public sealed partial class HistoryTabViewModel
{
    private int asks;

    /// <summary>
    /// Raised after a restore, when the list shows its new entry, so the focus can go there.
    /// </summary>
    public event EventHandler? Restored;

    /// <summary>
    /// Gets the popup at the Restore button, or <see langword="null"/> when none is open.
    /// </summary>
    [ObservableProperty]
    public partial HistoryRestoreViewModel? Popup { get; private set; }

    /// <summary>
    /// Gets or sets whether the editor holds unsaved changes of these values.
    /// </summary>
    internal Func<IReadOnlyList<MetadataKey>, bool>? HasUnsaved { get; set; }

    /// <summary>
    /// Gets or sets how the unsaved changes of these values are saved; <see langword="false"/> if they weren't.
    /// </summary>
    internal Func<IReadOnlyList<MetadataKey>, Task<bool>>? SaveUnsaved { get; set; }

    /// <summary>
    /// Gets or sets how many items the unsaved changes are of, or <see langword="null"/> for the item shown alone.
    /// </summary>
    internal Func<int?>? UnsavedItems { get; set; }

    /// <summary>
    /// Gets or sets how the unsaved changes of these values are dropped.
    /// </summary>
    internal Action<IReadOnlyList<MetadataKey>>? DiscardUnsaved { get; set; }

    /// <summary>
    /// Gets or sets how the panel shows the picture a RAW file is hidden behind by now.
    /// </summary>
    internal Func<Id<MediaItem>, Task>? ShowPicture { get; set; }

    /// <summary>
    /// Gets a task for the latest step of a restore, for tests.
    /// </summary>
    internal Task Restoring { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Asks about a restore: fills <see cref="Popup"/>, unless there's nothing to ask about any more.
    /// </summary>
    /// <param name="change">The change.</param>
    /// <param name="target">Which values.</param>
    /// <returns>A task that completes when the popup is filled.</returns>
    public Task AskAsync(HistoryChangeViewModel change, HistoryRestoreTarget target)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(target);

        if (itemId is not { } id || change.Entry is not { } entry)
        {
            return Task.CompletedTask;
        }

        var keys = entry.Values.Select(value => value.Key).Where(target.Includes).ToList();
        return Ask(new RestoreRequest(id, change.OperationId, target, keys, Name(entry, keys)));
    }

    // Asks about unsaved changes of the values first, then about the restore itself.
    private Task Ask(RestoreRequest request)
    {
        var ask = ++asks;
        if (HasUnsaved?.Invoke(request.Keys) == true)
        {
            Popup = new HistoryRestoreViewModel(
                () => { },
                ClosePopup,
                () => Restoring = SaveThenAskAsync(request, ask),
                () =>
                {
                    DiscardUnsaved?.Invoke(request.Keys);
                    Restoring = QuestionAsync(request, ask);
                })
            {
                IsUnsaved = true,
                Title = UnsavedItems?.Invoke() is { } count
                    ? localizer.Format("History_UnsavedBulk", count)
                    : localizer.Get("History_Unsaved"),
            };
            return Task.CompletedTask;
        }

        return Restoring = QuestionAsync(request, ask);
    }

    /// <summary>
    /// Closes the popup without doing anything.
    /// </summary>
    public void ClosePopup()
    {
        ++asks;
        Popup = null;
    }

    private async Task SaveThenAskAsync(RestoreRequest request, int ask)
    {
        Popup = null;
        if (SaveUnsaved is { } save && await save(request.Keys) && ask == asks)
        {
            await QuestionAsync(request, ask);
        }
    }

    private async Task QuestionAsync(RestoreRequest request, int ask)
    {
        HistoryRestorePreview? preview;
        try
        {
            preview = await sender.Send(new PreviewHistoryRestoreQuery(request.ItemId, request.OperationId, request.Target));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRestoreFailed(logger, ex);
            if (ask == asks)
            {
                // Nothing was asked yet, so trying again asks.
                NotifyFailed(request, () => RetryAsk(request));
            }

            return;
        }

        if (ask != asks || itemId != request.ItemId)
        {
            return;
        }

        if (preview is null)
        {
            Popup = null;
            Notify("History_Toast_Pruned");
            Loading = LoadAsync();
        }
        else if (preview.Values.Count == 0)
        {
            // It's all as it was already, e.g. put back elsewhere: the list says so once it's read again.
            Popup = null;
            Loading = LoadAsync();
        }
        else
        {
            Popup = Question(request, ask, preview);
        }
    }

    private HistoryRestoreViewModel Question(RestoreRequest request, int ask, HistoryRestorePreview preview)
    {
        Action confirm = () =>
        {
            if (ask == asks)
            {
                ClosePopup();
                Restoring = RestoreAsync(request);
            }
        };
        var tags = preview.Values.Where(value => value.Key.Tag is not null).ToList();
        var fields = preview.Values.Where(value => value.Key.Tag is null).ToList();
        var count = fields.Count + (tags.Count > 0 ? 1 : 0);
        var changedSince = fields.Count(value => value.ChangedSince) + (tags.Any(value => value.ChangedSince) ? 1 : 0);
        var unavailable = preview.Unavailable == 0 ? null : localizer.Counted("History_Popup_Unavailable", preview.Unavailable);
        if (count > 1)
        {
            var rows = fields.Select(value => new HistoryRestoreRow(
                    texts.Label(value.Key, value.Custom),
                    texts.Value(value.Key, value.After, value.Custom?.After)))
                .ToList();
            if (tags.Count > 0)
            {
                var changes = tags.Select(value => HistoryTexts.Has(value.After)
                    ? "+ " + value.After.Value!.Items[0]
                    : "− " + (value.Now.Value?.Items.FirstOrDefault() ?? value.Key.Tag!.Value));
                rows.Add(new HistoryRestoreRow(localizer.Get("Details_Tags"), string.Join("   ", changes)));
            }

            var time = preview.ChangedAt.ToLocalTime();
            return new HistoryRestoreViewModel(confirm, ClosePopup)
            {
                Title = localizer.Format("History_Popup_FieldsTitle", count),
                Intro = localizer.Format("History_Popup_Intro", Format.DateTime(time)),
                Rows = rows,
                ChangedSince = changedSince == 0 ? null : localizer.Counted("History_Popup_ChangedSince", changedSince),
                Unavailable = unavailable,
            };
        }

        if (tags.Count > 0)
        {
            return new HistoryRestoreViewModel(confirm, ClosePopup)
            {
                IsSingle = true,
                Title = localizer.Format("History_Popup_Title", localizer.Get("Details_Tags")),
                Now = TagList(tags.Select(value => value.Now)),
                After = TagList(tags.Select(value => value.After)),
                Unavailable = unavailable,
            };
        }

        var field = fields[0];
        return new HistoryRestoreViewModel(confirm, ClosePopup)
        {
            IsSingle = true,
            Title = localizer.Format("History_Popup_Title", texts.Label(field.Key, field.Custom)),
            Now = texts.Value(field.Key, field.Now, field.Custom?.Before),
            NowSource = texts.Source(field.Now.Source),
            After = texts.Value(field.Key, field.After, field.Custom?.After),
            AfterSource = texts.Source(field.After.Source),
            Outcome = field.After.Source switch
            {
                MetadataChangeSource.AI => localizer.Get("History_Outcome_Ai"),
                MetadataChangeSource.Technical => localizer.Get("History_Outcome_File"),
                MetadataChangeSource.Edited or MetadataChangeSource.Accepted => localizer.Get("History_Outcome_Own"),
                _ => null,
            },
            Unavailable = unavailable,
        };
    }

    private string TagList(IEnumerable<MetadataState> states) =>
        string.Join(", ", states.Where(HistoryTexts.Has).Select(state => state.Value!.Items[0])) is { Length: > 0 } list
            ? list
            : localizer.Get("History_Empty");

    private async Task RestoreAsync(RestoreRequest request)
    {
        HistoryRestoreResult? result;
        try
        {
            result = await sender.Send(new RestoreFromHistoryCommand(request.ItemId, request.OperationId, request.Target));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRestoreFailed(logger, ex);
            NotifyFailed(request, () => RetryRestore(request));
            return;
        }

        if (result is null)
        {
            Notify("History_Toast_Pruned");
        }
        else if (result.HiddenBehind is { } picture)
        {
            Notify("History_Toast_Paired");
            if (itemId == request.ItemId && ShowPicture is { } show)
            {
                await show(picture);
                return;
            }
        }
        else if (result.Keys.Count > 0)
        {
            NotifyRestored(result);
        }

        if (itemId != request.ItemId)
        {
            return;
        }

        // The change notification reads again too; the last read is the one that shows.
        Loading = LoadAsync();
        Task read;
        do
        {
            read = Loading;
            await read;
        }
        while (read != Loading);

        if (result is { Keys.Count: > 0 } && itemId == request.ItemId && Changes.Count > 0)
        {
            SelectedChange = Changes[0];
            Restored?.Invoke(this, EventArgs.Empty);
        }
    }

    private void NotifyRestored(HistoryRestoreResult result)
    {
        var tags = result.Keys.Any(key => key.Tag is not null);
        var fields = result.Keys.Where(key => key.Tag is null).ToList();
        var count = fields.Count + (tags ? 1 : 0);
        var message = count > 1
            ? localizer.Format("History_Toast_RestoredFields", count)
            : localizer.Format("History_Toast_Restored", tags ? localizer.Get("Details_Tags") : FieldName(fields[0]));
        var undo = new NotificationAction(localizer.Get("History_Undo"), () => Restoring = UndoAsync(result.OperationId));
        notifications?.Notify(new Notification(message, NotificationSeverity.Info, undo));
    }

    private async Task UndoAsync(Id<MetadataOperation> operationId)
    {
        try
        {
            var counts = await sender.Send(new UndoMetadataOperationCommand(operationId));
            if (counts.SkippedValues > 0)
            {
                notifications?.Notify(new Notification(localizer.Counted("History_Toast_Skipped", counts.SkippedValues)));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRestoreFailed(logger, ex);
            notifications?.Notify(new Notification(localizer.Get("History_Toast_UndoFailed"), NotificationSeverity.Error));
        }

        OnChanged(null);
    }

    // What a restore of these values is called: the one value's name, or their number.
    private RestoreName Name(ItemHistoryEntry entry, IReadOnlyList<MetadataKey> keys)
    {
        var fields = entry.Values.Where(value => value.Key.Tag is null && keys.Contains(value.Key)).ToList();
        var count = fields.Count + (keys.Any(key => key.Tag is not null) ? 1 : 0);
        return new RestoreName(
            count,
            count > 1 ? localizer.Format("History_Fields", count)
            : fields.Count == 1 ? texts.Label(fields[0].Key, fields[0].Custom)
            : localizer.Get("Details_Tags"));
    }

    // A field's name in the list shown, which knows the names of custom fields.
    private string FieldName(MetadataKey key) =>
        Changes.Select(change => change.Entry!).SelectMany(entry => entry.Values)
            .Where(value => value.Key == key)
            .Select(value => texts.Label(value.Key, value.Custom))
            .FirstOrDefault() ?? texts.Label(key, null);

    private void Notify(string key) => notifications?.Notify(new Notification(localizer.Get(key)));

    private Task RetryAsk(RestoreRequest request)
    {
        return itemId == request.ItemId ? Restoring = Ask(request) : Task.CompletedTask;
    }

    // A confirmed restore is tried again at once, unless its values got unsaved changes meanwhile.
    private Task RetryRestore(RestoreRequest request)
    {
        var unsaved = itemId == request.ItemId && HasUnsaved?.Invoke(request.Keys) == true;
        return Restoring = unsaved ? Ask(request) : RestoreAsync(request);
    }

    private void NotifyFailed(RestoreRequest request, Func<Task> tryAgain)
    {
        Popup = null;
        var retry = new NotificationAction(localizer.Get("History_TryAgain"), tryAgain);
        notifications?.Notify(new Notification(
            localizer.Format("History_Toast_Failed", request.Name.Text),
            NotificationSeverity.Error,
            retry));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't restore a value from the edit history")]
    private static partial void LogRestoreFailed(ILogger logger, Exception exception);

    private sealed record RestoreName(int Count, string Text);

    private sealed record RestoreRequest(
        Id<MediaItem> ItemId,
        Id<MetadataOperation> OperationId,
        HistoryRestoreTarget Target,
        IReadOnlyList<MetadataKey> Keys,
        RestoreName Name);
}
