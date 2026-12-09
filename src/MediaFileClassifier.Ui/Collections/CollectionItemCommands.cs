using Avalonia;
using Avalonia.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Collections;

/// <summary>
/// The commands that put items in collections and take them out (E11-S02-T03): Add to collection, whose submenu lists
/// the recent collections (D695), Remove from collection while one is open (D698), the Undo of the toast, and the manual
/// order's Move to start, Move to end and Alt+arrow moves (E11-S03, D703). All can be rebound in E16-S04.
/// </summary>
/// <param name="membership">Changes the memberships.</param>
/// <param name="selection">The media browser's selection.</param>
/// <param name="session">Holds the open library.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="logger">Logs a submenu that failed to load.</param>
/// <param name="ordering">Reorders the open collection, or <see langword="null"/> to offer no moves.</param>
/// <param name="covers">Pins an item as the open collection's cover, or <see langword="null"/> to offer no Set as cover.</param>
/// <param name="clock">Times the wait for the selection to settle, or <see langword="null"/> for the system clock.</param>
public sealed partial class CollectionItemCommands(
    CollectionMembership membership,
    SelectionModel selection,
    ILibrarySession session,
    Localizer localizer,
    ILogger<CollectionItemCommands>? logger = null,
    CollectionOrdering? ordering = null,
    CollectionCovers? covers = null,
    TimeProvider? clock = null) : ICommandContributor
{
    /// <summary>The ID of Add to collection.</summary>
    public const string AddTo = "item.add-to-collection";

    /// <summary>The ID of Remove from collection.</summary>
    public const string RemoveFrom = "item.remove-from-collection";

    /// <summary>The ID of Move to start.</summary>
    public const string MoveToStart = "item.move-to-start";

    /// <summary>The ID of Move to end.</summary>
    public const string MoveToEnd = "item.move-to-end";

    /// <summary>The ID of Set as cover.</summary>
    public const string SetAsCover = "item.set-as-cover";

    /// <summary>The ID of the move one place earlier, Alt+Left or Alt+Up.</summary>
    public const string MoveEarlier = "item.move-earlier";

    /// <summary>The ID of the move one place later, Alt+Right or Alt+Down.</summary>
    public const string MoveLater = "item.move-later";

    private static readonly TimeSpan RemoveLabelDelay = TimeSpan.FromMilliseconds(250);

    private readonly ILogger logger = logger ?? NullLogger<CollectionItemCommands>.Instance;

    /// <inheritdoc />
    public void Register(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        // Clicking the entry itself, e.g. from a keyboard shortcut, opens the picker.
        var add = registry.Add(new AppCommand(AddTo, CommandGroups.Item, 400, "Command_AddToCollection", PickAsync)
        {
            IconKey = "Icon.Collection",
            AppliesTo = () => selection.Count > 0 && session.Current is not null,
            SubmenuLoader = LoadSubmenuAsync,
        });
        var remove = registry.Add(new AppCommand(RemoveFrom, CommandGroups.Item, 410, "Command_RemoveFromCollection", membership.RemoveSelectedFromOpenAsync)
        {
            AppliesTo = () => selection.Count > 0 && membership.OpenCollection() is not null,
            DynamicLabel = membership.RemoveLabel,
        });

        // The label names the sub-collection that holds the selected items (D708), which takes a lookup per selection.
        // It waits for the selection to settle, so a shift-click range or a drag doesn't look up every step (MFC-1116).
        CancellationTokenSource? settling = null;
        selection.Changed += async (_, _) =>
        {
            settling?.Cancel();
            settling?.Dispose();
            var mine = settling = new CancellationTokenSource();
            try
            {
                await Task.Delay(RemoveLabelDelay, clock ?? TimeProvider.System, mine.Token);
                await membership.WatchRemoveTargetAsync();
                Avalonia.Threading.Dispatcher.UIThread.Post(remove.Refresh);
            }
            catch (OperationCanceledException)
            {
                // A newer change took over.
            }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
            {
                // The app or the library went away during the wait; there is no label left to update.
            }
        };
        registry.Add(new AppCommand(CollectionMembership.UndoCommandId, CommandGroups.ShortcutOnly, 23, "Collections_Undo", membership.UndoLastAsync)
        {
            InContextMenu = false,
            AppliesTo = () => membership.CanUndo,
        });

        if (ordering is not null)
        {
            // The manual order (D703): shown in the menus only while the collection is in that order with nothing narrowing it.
            registry.Add(new AppCommand(MoveToStart, CommandGroups.Item, 420, "Command_MoveToStart", ordering.MoveToStartAsync)
            {
                AppliesTo = () => selection.Count > 0 && ordering.CanReorder,
            });
            registry.Add(new AppCommand(MoveToEnd, CommandGroups.Item, 421, "Command_MoveToEnd", ordering.MoveToEndAsync)
            {
                AppliesTo = () => selection.Count > 0 && ordering.CanReorder,
            });
            registry.Add(new AppCommand(MoveEarlier, CommandGroups.ShortcutOnly, 24, "Command_MoveEarlier", () => ordering.NudgeAsync(-1))
            {
                InContextMenu = false,
                AppliesTo = () => selection.Count > 0 && ordering.CanReorder,
            });
            registry.Add(new AppCommand(MoveLater, CommandGroups.ShortcutOnly, 25, "Command_MoveLater", () => ordering.NudgeAsync(1))
            {
                InContextMenu = false,
                AppliesTo = () => selection.Count > 0 && ordering.CanReorder,
            });
        }

        if (covers is not null)
        {
            // One item, inside an open collection (E11-S03, D704): the cover is pinned and stays when the order changes.
            var cover = registry.Add(new AppCommand(SetAsCover, CommandGroups.Item, 430, "Command_SetAsCover", covers.SetSelectionAsCoverAsync)
            {
                AppliesTo = () => covers.CanSetSelectionAsCover,
            });
            covers.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(CollectionCovers.CanSetSelectionAsCover))
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(cover.Refresh);
                }
            };
        }

        session.CurrentChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(add.Refresh);
    }

    private async Task PickAsync() => await membership.PickAsync(await membership.SelectedIdsAsync());

    private async Task<IReadOnlyList<IMenuEntry>> LoadSubmenuAsync(CancellationToken cancellationToken)
    {
        try
        {
            var itemIds = await membership.SelectedIdsAsync();
            if (itemIds.Count == 0)
            {
                return [];
            }

            var (recent, total) = await membership.RecentChoicesAsync(itemIds, cancellationToken);
            List<IMenuEntry> entries =
            [
                .. recent.Select(choice => new MenuAction(
                    choice.Collection.Name,
                    () => membership.ToggleAsync(choice, itemIds),
                    choice.State switch
                    {
                        MembershipState.All => Resource("Icon.Check"),
                        MembershipState.Some => Resource("Icon.Partial"),
                        _ => null,
                    })),
            ];
            if (entries.Count > 0)
            {
                entries.Add(new MenuSeparator());
            }

            if (total > CollectionMembership.RecentCount)
            {
                entries.Add(new MenuAction(localizer.Get("Collections_More"), () => membership.PickAsync(itemIds)));
            }

            entries.Add(new MenuAction(localizer.Get("Collections_NewEllipsis"), () => membership.AddToNewAsync(itemIds), Resource("Icon.Add")));
            return entries;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogSubmenuFailed(logger, ex);
            return [];
        }
    }

    private static Geometry? Resource(string key) =>
        Application.Current?.TryGetResource(key, null, out var resource) == true ? resource as Geometry : null;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't list the collections for Add to collection")]
    private static partial void LogSubmenuFailed(ILogger logger, Exception exception);
}
