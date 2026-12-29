using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.SavedSearches.DeleteSavedSearch;
using MediaFileClassifier.UseCases.SavedSearches.GetSavedSearches;
using MediaFileClassifier.UseCases.SavedSearches.OpenSavedSearch;
using MediaFileClassifier.UseCases.SavedSearches.RenameSavedSearch;
using MediaFileClassifier.UseCases.SavedSearches.SaveSearch;
using MediaFileClassifier.UseCases.SavedSearches.UpdateSavedSearch;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediatR;

namespace MediaFileClassifier.Ui.SavedSearches;

/// <summary>
/// Saves, opens, updates, renames and deletes saved searches (E09-S09-T02, D783–D785), from the star button in the search
/// box and from the navigation entries. It remembers which saved search the current search was opened from, so the star
/// shows it filled and offers Update once the search differs.
/// </summary>
public sealed class SavedSearchManager
{
    /// <summary>
    /// The command ID the Undo button of the "Updated" toast runs.
    /// </summary>
    public const string UndoCommandId = "saved-search.undo-update";

    private const string ToastKey = "saved-searches";

    private readonly ISender sender;
    private readonly ISavedSearchDialogs dialogs;
    private readonly Localizer localizer;
    private readonly INotificationService notifications;
    private (Id<SavedSearch> Id, SearchDefinition Previous, SavedSearchQuery? Stored)? undo;

    /// <summary>
    /// Initializes a new instance of the <see cref="SavedSearchManager"/> class.
    /// </summary>
    /// <param name="sender">Runs the use cases.</param>
    /// <param name="dialogs">Shows the rename and delete dialogs.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="notifications">Shows the toasts.</param>
    /// <param name="session">Holds the open library; opening another one forgets the opened saved search.</param>
    public SavedSearchManager(ISender sender, ISavedSearchDialogs dialogs, Localizer localizer, INotificationService notifications, ILibrarySession? session = null)
    {
        this.sender = sender;
        this.dialogs = dialogs;
        this.localizer = localizer;
        this.notifications = notifications;
        if (session is not null)
        {
            session.CurrentChanged += (_, _) =>
            {
                undo = null;
                SetOpened(null);
            };
        }
    }

    /// <summary>
    /// Raised when <see cref="Opened"/> changes, or a saved search was added, renamed, updated or deleted.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Raised when a saved search's search was replaced (an update or its undo), with its ID: counts taken for the old one no longer hold.
    /// </summary>
    public event EventHandler<Id<SavedSearch>>? Updated;

    /// <summary>
    /// Gets the saved search the current search was opened from or last saved as, with the search it stores, or
    /// <see langword="null"/>.
    /// </summary>
    public OpenedSearch? Opened { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the last update can be undone.
    /// </summary>
    public bool CanUndo => undo is not null;

    /// <summary>
    /// Gets or sets what puts an opened search back in the search box and runs it; set by the composition root.
    /// </summary>
    public Action<SearchDefinition>? ShowSearch { get; set; }

    /// <summary>
    /// Gets or sets what selects the saved search's entry in the navigation panel after it was saved or opened, or
    /// <see langword="null"/> for none (E09-S09-T03).
    /// </summary>
    public Func<Id<SavedSearch>, Task>? SelectEntry { get; set; }

    /// <summary>
    /// Gets the names of every saved search, for the name check and the default name.
    /// </summary>
    /// <returns>The names.</returns>
    public async Task<IReadOnlyList<string>> NamesAsync() =>
        [.. (await sender.Send(new GetSavedSearchesQuery())).Select(summary => summary.Name)];

    /// <summary>
    /// Saves a search under a name, remembers it as opened and selects its entry; a toast confirms.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <param name="search">The search.</param>
    /// <returns>Why it wasn't saved, ready to show under the name, or <see langword="null"/> when it was.</returns>
    public async Task<string?> SaveAsync(string name, SearchDefinition search)
    {
        ArgumentNullException.ThrowIfNull(search);
        SaveSearchResult result;
        try
        {
            result = await sender.Send(new SaveSearchCommand(name, search));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return localizer.Format("SavedSearch_SaveFailed", exception.Message);
        }

        if (result is not { Outcome: SaveSearchOutcome.Saved, Id: { } id })
        {
            return Describe(result.Outcome, name.Trim());
        }

        var trimmed = name.Trim();
        SetOpened(new OpenedSearch(id, trimmed, search));
        notifications.Notify(new Notification(localizer.Format("SavedSearch_Toast_Saved", trimmed), NotificationSeverity.Success, Key: ToastKey));
        if (SelectEntry is { } select)
        {
            await select(id);
        }

        return null;
    }

    /// <summary>
    /// Overwrites the opened saved search with the current search, without asking; the toast offers Undo (D784).
    /// </summary>
    /// <param name="current">The current search.</param>
    /// <returns>A task that completes when it's updated.</returns>
    public async Task UpdateAsync(SearchDefinition current)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (Opened is not { } opened)
        {
            return;
        }

        SaveSearchOutcome outcome;
        try
        {
            outcome = await sender.Send(new UpdateSavedSearchCommand(opened.Id, current));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            notifications.Notify(new Notification(localizer.Format("SavedSearch_SaveFailed", exception.Message), NotificationSeverity.Warning, Key: ToastKey));
            return;
        }

        if (outcome != SaveSearchOutcome.Saved)
        {
            notifications.Notify(new Notification(Describe(outcome, opened.Name), NotificationSeverity.Warning, Key: ToastKey));
            if (outcome == SaveSearchOutcome.NotFound)
            {
                SetOpened(null);
            }

            return;
        }

        undo = (opened.Id, opened.Search, opened.Stored);
        Updated?.Invoke(this, opened.Id);
        SetOpened(opened with { Search = current, Stored = null });
        notifications.Notify(new Notification(
            localizer.Format("SavedSearch_Toast_Updated", opened.Name),
            NotificationSeverity.Success,
            new NotificationAction(localizer["SavedSearch_Undo"], UndoCommandId),
            ToastKey));
    }

    /// <summary>
    /// Puts back the search the last update replaced.
    /// </summary>
    /// <returns>A task that completes when it's put back.</returns>
    public async Task UndoUpdateAsync()
    {
        if (undo is not var (id, previous, stored))
        {
            return;
        }

        undo = null;
        try
        {
            if (await sender.Send(new UpdateSavedSearchCommand(id, previous) { Stored = stored }) != SaveSearchOutcome.Saved)
            {
                return;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            notifications.Notify(new Notification(localizer.Format("SavedSearch_SaveFailed", exception.Message), NotificationSeverity.Warning, Key: ToastKey));
            return;
        }

        Updated?.Invoke(this, id);
        if (Opened is { } opened && opened.Id == id)
        {
            SetOpened(opened with { Search = previous, Stored = stored });
        }
    }

    /// <summary>
    /// Opens a saved search: puts its text, picture or items, filters and order back and runs it over the whole library
    /// (D784, DNEW-3).
    /// </summary>
    /// <param name="id">The saved search.</param>
    /// <returns>Whether it could run.</returns>
    public async Task<bool> OpenAsync(Id<SavedSearch> id)
    {
        OpenedSavedSearch? opened;
        try
        {
            opened = await sender.Send(new OpenSavedSearchQuery(id));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            notifications.Notify(new Notification(localizer.Format("SavedSearch_OpenFailed", exception.Message), NotificationSeverity.Warning, Key: ToastKey));
            return false;
        }

        if (opened is null)
        {
            Changed?.Invoke(this, EventArgs.Empty);
            return false;
        }

        if (opened.Search is not { } search)
        {
            notifications.Notify(new Notification(localizer.Format("SavedSearch_ItemsGone", opened.Name), NotificationSeverity.Warning, Key: ToastKey));
            return false;
        }

        ShowSearch?.Invoke(search);
        SetOpened(new OpenedSearch(id, opened.Name, search) { Stored = opened.Stored });
        if (opened.IsFieldGone)
        {
            notifications.Notify(new Notification(localizer.Get("SavedSearch_FilterGone"), NotificationSeverity.Warning, Key: ToastKey));
        }

        return true;
    }

    /// <summary>
    /// Renames a saved search in the small name dialog (F2, D785).
    /// </summary>
    /// <param name="id">The saved search.</param>
    /// <param name="currentName">Its name now.</param>
    /// <returns>Whether it was renamed.</returns>
    public async Task<bool> RenameAsync(Id<SavedSearch> id, string currentName)
    {
        var others = (await NamesAsync()).Where(name => !SavedSearch.IsSameName(name, currentName)).ToList();
        var dialog = new SavedSearchNameViewModel(
            localizer["SavedSearch_RenameTitle"],
            localizer["SavedSearch_RenameConfirm"],
            currentName,
            others,
            async name =>
            {
                var outcome = await sender.Send(new RenameSavedSearchCommand(id, name));
                return outcome == SaveSearchOutcome.Saved ? null : Describe(outcome, name.Trim());
            },
            localizer);
        if (!await dialogs.ShowNameAsync(dialog) || dialog.SavedName is not { } saved)
        {
            return false;
        }

        if (Opened is { } opened && opened.Id == id)
        {
            Opened = opened with { Name = saved };
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Deletes a saved search once the user confirms; nothing else is touched and there's no undo (D785).
    /// </summary>
    /// <param name="id">The saved search.</param>
    /// <param name="name">Its name.</param>
    /// <returns>Whether it was deleted.</returns>
    public async Task<bool> DeleteAsync(Id<SavedSearch> id, string name)
    {
        if (!await dialogs.ConfirmDeleteAsync(new DeleteSavedSearchViewModel(name, localizer)))
        {
            return false;
        }

        bool deleted;
        try
        {
            deleted = await sender.Send(new DeleteSavedSearchCommand(id));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            notifications.Notify(new Notification(localizer.Format("SavedSearch_DeleteFailed", exception.Message), NotificationSeverity.Warning, Key: ToastKey));
            return false;
        }

        if (undo?.Id == id)
        {
            undo = null;
        }

        if (Opened?.Id == id)
        {
            SetOpened(null);
        }
        else
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return deleted;
    }

    /// <summary>
    /// Forgets which saved search the current search came from, e.g. when another entry of the panel is picked.
    /// </summary>
    public void Forget() => SetOpened(null);

    private void SetOpened(OpenedSearch? opened)
    {
        Opened = opened;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private string Describe(SaveSearchOutcome outcome, string name) => outcome switch
    {
        SaveSearchOutcome.NameTaken => localizer.Format("SavedSearch_NameExists", name),
        SaveSearchOutcome.InvalidName => localizer[name.Length == 0 ? "SavedSearch_NameBlank" : "SavedSearch_NameTooLong"],
        SaveSearchOutcome.NothingToSave => localizer["SavedSearch_NothingToSave"],
        SaveSearchOutcome.ImageUnavailable => localizer["SavedSearch_ImageUnavailable"],
        _ => localizer["SavedSearch_Gone"],
    };
}

/// <summary>
/// The saved search the current search was opened from.
/// </summary>
/// <param name="Id">Its ID.</param>
/// <param name="Name">Its name.</param>
/// <param name="Search">The search it stores.</param>
public sealed record OpenedSearch(Id<SavedSearch> Id, string Name, SearchDefinition Search)
{
    /// <summary>
    /// Gets the search as it is stored, when it was opened: with the filters of deleted custom fields, which
    /// <see cref="Search"/> leaves out.
    /// </summary>
    public SavedSearchQuery? Stored { get; init; }
}
