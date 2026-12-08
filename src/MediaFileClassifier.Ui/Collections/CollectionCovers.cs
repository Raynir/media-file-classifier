using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Collections;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Collections.GetCollectionCovers;
using MediaFileClassifier.UseCases.Collections.SetCollectionCover;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Collections;

/// <summary>
/// The covers of collections (E11-S03-T03, D704, D705): it shows each one's picture in the navigation panel, and runs the
/// commands that choose it: Set as cover for the selected item, "Use an item from this collection…" (pick mode, until the
/// user clicks an item or cancels), "Choose image file…" and Reset cover. Failures are said in a toast and leave the
/// cover as it was. Use it on the UI thread.
/// </summary>
public sealed partial class CollectionCovers : ObservableObject
{
    private readonly ISender sender;
    private readonly ILibrarySession session;
    private readonly ThumbnailLoader thumbnails;
    private readonly ThumbnailBitmapCache bitmaps;
    private readonly ICollectionCoverStore store;
    private readonly ICoverImagePicker picker;
    private readonly INotificationService notifications;
    private readonly Localizer localizer;
    private readonly SelectionModel selection;
    private readonly CollectionMembership membership;
    private readonly ILogger logger;
    private Id<Collection>? pickingFor;

    /// <summary>
    /// Initializes a new instance of the <see cref="CollectionCovers"/> class.
    /// </summary>
    /// <param name="sender">Sends the cover commands and query.</param>
    /// <param name="session">Holds the open library.</param>
    /// <param name="thumbnails">Loads item thumbnails.</param>
    /// <param name="bitmaps">The decoded pictures.</param>
    /// <param name="store">The stored custom covers.</param>
    /// <param name="picker">Asks for an image file.</param>
    /// <param name="notifications">Shows the failures.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="selection">The browser's selection.</param>
    /// <param name="membership">Knows the open collection.</param>
    /// <param name="logger">Logs a cover that couldn't be loaded.</param>
    public CollectionCovers(
        ISender sender,
        ILibrarySession session,
        ThumbnailLoader thumbnails,
        ThumbnailBitmapCache bitmaps,
        ICollectionCoverStore store,
        ICoverImagePicker picker,
        INotificationService notifications,
        Localizer localizer,
        SelectionModel selection,
        CollectionMembership membership,
        ILogger<CollectionCovers>? logger = null)
    {
        this.sender = sender;
        this.session = session;
        this.thumbnails = thumbnails;
        this.bitmaps = bitmaps;
        this.store = store;
        this.picker = picker;
        this.notifications = notifications;
        this.localizer = localizer;
        this.selection = selection;
        this.membership = membership;
        this.logger = logger ?? NullLogger<CollectionCovers>.Instance;
        selection.Changed += (_, _) => OnSelectionChanged();
    }

    /// <summary>
    /// Gets a value indicating whether the user is picking an item for the cover: the next item clicked becomes it.
    /// </summary>
    [ObservableProperty]
    public partial bool IsPicking { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the selected item can be set as the cover: one item, in an open collection.
    /// </summary>
    public bool CanSetSelectionAsCover => selection.Count == 1 && membership.OpenCollection() is not null;

    /// <summary>
    /// Shows the covers in the entries, and in the entries below them: each collection entry gets its picture, and the
    /// icon again when the collection has nothing to show. Pictures that haven't changed aren't loaded again.
    /// </summary>
    /// <param name="entries">The entries of the navigation section.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the pictures are in place.</returns>
    public async Task ApplyAsync(IEnumerable<NavigationEntry> entries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);

        IReadOnlyDictionary<Id<Collection>, CollectionCover> covers;
        try
        {
            covers = await sender.Send(new GetCollectionCoversQuery(), cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            // E.g. the library closed meanwhile; the entries keep their icons.
            logger.LogWarning(ex, "Couldn't read the collection covers");
            return;
        }

        foreach (var entry in entries.SelectMany(Flatten).Where(entry => entry.Scope is CollectionScope))
        {
            var id = ((CollectionScope)entry.Scope!).CollectionId;
            if (!covers.TryGetValue(id, out var cover))
            {
                entry.SetCover(null, null);
                continue;
            }

            var key = KeyOf(cover);
            if (key == entry.CoverKey)
            {
                continue;
            }

            var lease = await LoadAsync(cover, cancellationToken);
            entry.SetCover(lease is null ? null : key, lease);
        }
    }

    /// <summary>
    /// Asks for an image file and makes it the collection's cover; says why if it can't be used.
    /// </summary>
    /// <param name="id">The collection.</param>
    /// <returns>A task that completes when the cover is set or the user cancelled.</returns>
    public async Task ChooseImageAsync(Id<Collection> id)
    {
        string? path;
        try
        {
            path = await picker.PickAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            logger.LogWarning(ex, "The cover image picker failed");
            Fail(CoverImageProblem.Unreadable);
            return;
        }

        if (path is not null)
        {
            await UseImageAsync(id, path);
        }
    }

    /// <summary>
    /// Makes an image file, e.g. one dropped on the collection, its cover; says why if it can't be used.
    /// </summary>
    /// <param name="id">The collection.</param>
    /// <param name="path">The image file.</param>
    /// <returns>A task that completes when the cover is set or has failed.</returns>
    public async Task UseImageAsync(Id<Collection> id, string path)
    {
        try
        {
            var result = await sender.Send(new SetCollectionCoverImageCommand(id, path));
            if (result.Problem is { } problem)
            {
                Fail(problem);
            }
            else if (!result.IsSet)
            {
                notifications.Notify(new Notification(localizer["Cover_Gone"], NotificationSeverity.Info));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException)
        {
            logger.LogWarning(ex, "Couldn't use the image as a collection cover");
            Fail(CoverImageProblem.Unreadable);
        }
    }

    /// <summary>
    /// Takes a collection back to its default cover, the first item.
    /// </summary>
    /// <param name="id">The collection.</param>
    /// <returns>A task that completes when the cover is reset.</returns>
    public async Task ResetAsync(Id<Collection> id)
    {
        try
        {
            await sender.Send(new ResetCollectionCoverCommand(id));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            logger.LogWarning(ex, "Couldn't reset the collection cover");
            Fail(CoverImageProblem.Unreadable);
        }
    }

    /// <summary>
    /// Pins the selected item of the open collection as its cover.
    /// </summary>
    /// <returns>A task that completes when the cover is set.</returns>
    public async Task SetSelectionAsCoverAsync()
    {
        if (!CanSetSelectionAsCover || membership.OpenCollection() is not { } open)
        {
            return;
        }

        var ids = await membership.SelectedIdsAsync();
        if (ids.Count == 1)
        {
            await PinAsync(open.Id, ids[0]);
        }
    }

    /// <summary>
    /// Starts the pick of an item for a collection's cover: the hint strip shows, and the next item clicked becomes the
    /// cover. Nothing happens when the collection is empty or isn't the open one.
    /// </summary>
    /// <param name="id">The collection, which must be the one open.</param>
    public void StartPick(Id<Collection> id)
    {
        if (membership.OpenCollection() is not { } open || open.Id != id)
        {
            return;
        }

        pickingFor = id;
        if (selection.Count > 0)
        {
            // Nothing selected, so that clicking an item, even the one that was selected, is a change to react to.
            selection.Clear();
        }

        IsPicking = true;
    }

    /// <summary>
    /// Ends the pick without changing the cover.
    /// </summary>
    public void CancelPick()
    {
        pickingFor = null;
        IsPicking = false;
    }

    private static IEnumerable<NavigationEntry> Flatten(NavigationEntry entry) =>
        new[] { entry }.Concat(entry.Children.Where(child => child.Key.Length > 0).SelectMany(Flatten));

    private static string KeyOf(CollectionCover cover) =>
        cover.CustomFile is { } file ? "file:" + file : FormattableString.Invariant($"item:{cover.ItemId}:{cover.ItemFileModifiedAt?.UtcTicks}");

    private async Task<ThumbnailLease?> LoadAsync(CollectionCover cover, CancellationToken cancellationToken)
    {
        try
        {
            if (cover.CustomFile is { } file && session.Current?.Layout is { } layout && store.Find(layout, file) is { } path)
            {
                return await bitmaps.LoadAsync(path, File.GetLastWriteTimeUtc(path).Ticks, cancellationToken);
            }

            // No custom image, or its file is gone: the item's thumbnail.

            return cover is { ItemId: { } itemId, ItemFileModifiedAt: { } modified }
                ? await thumbnails.LoadAsync(itemId, modified, ThumbnailSize.Small, cancellationToken)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The library's drive went away: the icon stays.
            logger.LogWarning(ex, "Couldn't load a collection cover");
            return null;
        }
    }

    private void OnSelectionChanged()
    {
        OnPropertyChanged(nameof(CanSetSelectionAsCover));
        if (!IsPicking || pickingFor is not { } id)
        {
            return;
        }

        if (membership.OpenCollection() is not { } open || open.Id != id)
        {
            // The user went to another entry.
            CancelPick();
            return;
        }

        if (selection.Count == 1 && selection.FocusedId is { } item)
        {
            CancelPick();
            _ = PinAsync(id, item);
        }
    }

    private async Task PinAsync(Id<Collection> id, Id<MediaItem> item)
    {
        try
        {
            if (!await sender.Send(new SetCollectionCoverItemCommand(id, item)))
            {
                // The item is not a direct member of the collection (e.g. shown through a sub-collection), or the collection is gone.
                notifications.Notify(new Notification(localizer["Cover_Gone"], NotificationSeverity.Info));
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            logger.LogWarning(ex, "Couldn't set the collection cover");
            Fail(CoverImageProblem.Unreadable);
        }
    }

    private void Fail(CoverImageProblem problem)
    {
        var reason = localizer["Cover_Problem_" + problem];
        notifications.Notify(new Notification(localizer.Format("Cover_Error", reason), NotificationSeverity.Warning));
    }
}
