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
/// the recent collections (D695), Remove from collection while one is open (D698), and the Undo of the toast. None has a
/// default shortcut; all can be rebound in E16-S04.
/// </summary>
/// <param name="membership">Changes the memberships.</param>
/// <param name="selection">The media browser's selection.</param>
/// <param name="session">Holds the open library.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="logger">Logs a submenu that failed to load.</param>
public sealed partial class CollectionItemCommands(
    CollectionMembership membership,
    SelectionModel selection,
    ILibrarySession session,
    Localizer localizer,
    ILogger<CollectionItemCommands>? logger = null) : ICommandContributor
{
    /// <summary>The ID of Add to collection.</summary>
    public const string AddTo = "item.add-to-collection";

    /// <summary>The ID of Remove from collection.</summary>
    public const string RemoveFrom = "item.remove-from-collection";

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
        registry.Add(new AppCommand(RemoveFrom, CommandGroups.Item, 410, "Command_RemoveFromCollection", membership.RemoveSelectedFromOpenAsync)
        {
            AppliesTo = () => selection.Count > 0 && membership.OpenCollection() is not null,
            DynamicLabel = () => membership.OpenCollection() is { } open ? localizer.Format("Collections_RemoveFrom", open.Name.Replace("_", "__", StringComparison.Ordinal)) : null,
        });
        registry.Add(new AppCommand(CollectionMembership.UndoCommandId, CommandGroups.ShortcutOnly, 23, "Collections_Undo", membership.UndoLastAsync)
        {
            InContextMenu = false,
            AppliesTo = () => membership.CanUndo,
        });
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
