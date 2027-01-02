using System.Collections.ObjectModel;
using Avalonia.Input;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Collections.GetCollectionTree;
using MediatR;

namespace MediaFileClassifier.Ui.Collections;

/// <summary>
/// The Collections section of the navigation panel (E11-S02-T02, E11-S04-T02): the collections as a tree, siblings A–Z, with
/// their own item counts, between Library and Folders (D706). The header has New collection; an entry's context menu has
/// Open, New sub-collection…, Move to…, Rename and Delete. Picking an entry browses the collection's items. A collection
/// dropped on another one, or on the header for the top level, is moved there (D707). Which parents are expanded is kept
/// with the library.
/// </summary>
public sealed class CollectionNavigation : INavigationContributor
{
    /// <summary>The section key.</summary>
    public const string SectionKey = "collections";

    private const string EmptyKey = "none";

    private readonly ISender sender;
    private readonly Localizer localizer;
    private readonly CollectionManager manager;
    private readonly CollectionMembership membership;
    private readonly CollectionMover mover;
    private readonly CollectionCovers? covers;
    private readonly ISettingsStore? settings;
    private readonly Dictionary<Id<Collection>, NavigationEntry> known = [];
    private HashSet<Id<Collection>> expanded = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="CollectionNavigation"/> class.
    /// </summary>
    /// <param name="sender">Sends the collection query.</param>
    /// <param name="manager">Creates, renames and deletes collections.</param>
    /// <param name="membership">Adds the items dropped on a collection.</param>
    /// <param name="mover">Moves a collection dropped on another one.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="settings">Keeps which collections are expanded in the library, or <see langword="null"/> for none.</param>
    /// <param name="covers">Shows the collections' covers, or <see langword="null"/> to keep the icons.</param>
    public CollectionNavigation(
        ISender sender,
        CollectionManager manager,
        CollectionMembership membership,
        CollectionMover mover,
        Localizer localizer,
        ISettingsStore? settings = null,
        CollectionCovers? covers = null)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(membership);
        ArgumentNullException.ThrowIfNull(mover);
        ArgumentNullException.ThrowIfNull(localizer);

        this.sender = sender;
        this.manager = manager;
        this.membership = membership;
        this.mover = mover;
        this.localizer = localizer;
        this.settings = settings;
        this.covers = covers;
        var create = new AsyncRelayCommand(() => manager.CreateAsync());
        Section = new NavigationSection(SectionKey, localizer.Get("Navigation_Collections"), order: 50)
        {
            Action = create,
            ActionLabel = localizer.Get("Collections_New"),
            ActionIconKey = "Icon.Add",
            Actions = [new NavigationAction(localizer.Get("Collections_NewEllipsis"), create)],

            // Dropping a collection on the header makes it top-level (D707).
            CollectionDropRule = payload => Rule(payload, target: null),
            DropCollection = payload => mover.MoveAsync(payload.CollectionId, payload.Name, parentId: null, parentName: null),
        };
    }

    /// <inheritdoc />
    public NavigationSection Section { get; }

    /// <inheritdoc />
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var tree = await sender.Send(new GetCollectionTreeQuery(), cancellationToken);
        expanded = LoadExpanded();
        List<NavigationEntry> roots;
        Dictionary<NavigationEntry, List<NavigationEntry>> children = [];
        if (tree.Count == 0)
        {
            known.Clear();
            if (expanded.Count > 0)
            {
                expanded.Clear();
                SaveExpanded();
            }

            roots = [Section.Entries.FirstOrDefault(entry => entry.Key == EmptyKey)
                ?? new NavigationEntry(EmptyKey, localizer.Get("Collections_Empty"), string.Empty, scope: null) { IsMuted = true }];
        }
        else
        {
            var seen = new HashSet<Id<Collection>>();
            roots = [.. tree.Select(node => Build(node, parentPath: null, children, seen))];
            foreach (var gone in known.Keys.Where(id => !seen.Contains(id)).ToList())
            {
                known.Remove(gone);
            }

            // Collections that went no longer count as expanded.
            if (expanded.RemoveWhere(id => !seen.Contains(id)) > 0)
            {
                SaveExpanded();
            }
        }

        // A collection that moved is taken out of its old parent before it goes in the new one, and it is the same entry, so
        // its expanded state and selection stay.
        Detach(Section.Entries, roots, children);
        Place(Section.Entries, roots, children);
        if (covers is not null)
        {
            await covers.ApplyAsync(Section.Entries, cancellationToken);
        }
    }

    private static void Detach(ObservableCollection<NavigationEntry> shown, List<NavigationEntry> desired, Dictionary<NavigationEntry, List<NavigationEntry>> children)
    {
        for (var index = shown.Count - 1; index >= 0; index--)
        {
            if (!desired.Contains(shown[index]))
            {
                shown.RemoveAt(index);
            }
        }

        foreach (var entry in shown)
        {
            if (children.TryGetValue(entry, out var wanted))
            {
                Detach(entry.Children, wanted, children);
            }
        }
    }

    private static void Place(ObservableCollection<NavigationEntry> shown, List<NavigationEntry> desired, Dictionary<NavigationEntry, List<NavigationEntry>> children)
    {
        for (var index = 0; index < desired.Count; index++)
        {
            var entry = desired[index];
            var at = shown.IndexOf(entry);
            if (at < 0)
            {
                shown.Insert(index, entry);
            }
            else if (at != index)
            {
                shown.Move(at, index);
            }

            if (children.TryGetValue(entry, out var wanted))
            {
                Place(entry.Children, wanted, children);
            }
        }
    }

    private NavigationEntry Build(CollectionTreeNode node, string? parentPath, Dictionary<NavigationEntry, List<NavigationEntry>> children, HashSet<Id<Collection>> seen)
    {
        var summary = node.Collection;
        seen.Add(summary.Id);
        if (!known.TryGetValue(summary.Id, out var entry))
        {
            entry = Create(summary);
            known[summary.Id] = entry;
        }

        var path = parentPath is null ? summary.Name : $"{parentPath} / {summary.Name}";
        entry.Label = summary.Name;
        entry.Count = summary.ItemCount;
        entry.ParentCollectionId = summary.ParentId;

        // Only a parent has sub-collections to include, so a leaf's flag doesn't change what opening it shows.
        entry.Scope = new CollectionScope(summary.Id, node.Children.Count > 0 && summary.IncludeSubCollections);
        entry.Description = parentPath is null ? null : path;
        entry.IsParent = node.Children.Count > 0;

        // A parent's tooltip adds what its sub-collections hold (design E11-S04).
        entry.ToolTipText = node.Children.Count == 0
            ? null
            : localizer.Plural("Collections_TooltipParent", summary.ItemCount, path, Format.Number(summary.ItemCount), Format.Number(node.SubCollectionItemCount));
        children[entry] = [.. node.Children.Select(child => Build(child, path, children, seen))];
        return entry;
    }

    private NavigationEntry Create(CollectionSummary summary)
    {
        var id = summary.Id;
        var entry = new NavigationEntry(id.ToString(), summary.Name, "Icon.Collection", new CollectionScope(id))
        {
            CollectionId = id,
            IsExpanded = expanded.Contains(id),
        };

        // Dropped items are only added, never moved (D697); the label is read when it happens, so a rename shows.
        entry.DropItems = payload => membership.DropAsync(id, entry.Label, payload);
        entry.DropHint = payload => membership.DropHint(entry.Label, payload);
        entry.CollectionDropRule = payload => Rule(payload, entry);
        entry.DropCollection = payload => mover.MoveAsync(payload.CollectionId, payload.Name, id, entry.Label);
        entry.Actions =
        [
            new NavigationAction(localizer.Get("Collections_Open"), new RelayCommand(() => manager.Open(entry))),
            new NavigationAction(localizer.Get("Collections_NewSub"), new AsyncRelayCommand(() => manager.CreateAsync(parentId: id, parentName: entry.Label))),
            new NavigationAction(localizer.Get("Collections_MoveTo"), new AsyncRelayCommand(() => mover.MoveToAsync(id, entry.Label))),
            .. CoverActions(entry),
            new NavigationAction(localizer.Get("Collections_Rename"), new AsyncRelayCommand(() => manager.RenameAsync(id, entry.Label)), Key.F2),
            new NavigationAction(localizer.Get("Collections_Delete"), new AsyncRelayCommand(() => manager.DeleteAsync(id, entry.Label)), Key.Delete),
        ];
        entry.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NavigationEntry.IsExpanded))
            {
                OnExpandedChanged(id, entry.IsExpanded);
            }
        };
        return entry;
    }

    // What dropping a dragged collection would do: moving next to where it is, onto itself or into its own subtree does
    // nothing, and the subtree is refused with a reason (D707).
    private CollectionDropHint Rule(CollectionDragPayload payload, NavigationEntry? target)
    {
        known.TryGetValue(payload.CollectionId, out var dragged);
        if (target is null)
        {
            return dragged?.ParentCollectionId is null
                ? new CollectionDropHint(false, string.Empty)
                : new CollectionDropHint(true, localizer.Format("Collections_MoveHintTop", payload.Name));
        }

        if (dragged is null || target.CollectionId == payload.CollectionId || dragged.ParentCollectionId == target.CollectionId)
        {
            return new CollectionDropHint(false, string.Empty);
        }

        return dragged.Find(entry => ReferenceEquals(entry, target)) is not null
            ? new CollectionDropHint(false, localizer["Collections_MoveCycle"])
            : new CollectionDropHint(true, localizer.Format("Collections_MoveHintInto", payload.Name, target.Label));
    }

    private void OnExpandedChanged(Id<Collection> id, bool isExpanded)
    {
        if (isExpanded ? expanded.Add(id) : expanded.Remove(id))
        {
            SaveExpanded();
        }
    }

    private HashSet<Id<Collection>> LoadExpanded()
    {
        if (settings is null || !settings.IsAvailable(SettingScope.Library))
        {
            return [];
        }

        return [.. settings.Get(KnownSettings.CollectionsExpanded)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(text => Guid.TryParse(text, out var guid) ? new Id<Collection>(guid) : (Id<Collection>?)null)
            .OfType<Id<Collection>>()];
    }

    private void SaveExpanded()
    {
        if (settings is null || !settings.IsAvailable(SettingScope.Library))
        {
            return;
        }

        try
        {
            settings.SetValue(KnownSettings.CollectionsExpanded, string.Join(',', expanded.Select(id => id.Value.ToString()).Order(StringComparer.Ordinal)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            // The library closed or can't be written; the tree is then just not remembered this time.
        }
    }

    // Change cover… (E11-S03-T03): the three choices of its submenu, flat in the entry's context menu.
    private IEnumerable<NavigationAction> CoverActions(NavigationEntry entry)
    {
        if (covers is not { } cover || entry.Scope is not CollectionScope scope)
        {
            return [];
        }

        var id = scope.CollectionId;
        return
        [
            new NavigationAction(localizer.Get("Collections_UseItemAsCover"), new RelayCommand(() =>
            {
                manager.Open(entry);
                cover.StartPick(id);
            })),
            new NavigationAction(localizer.Get("Collections_ChooseCoverImage"), new AsyncRelayCommand(() => cover.ChooseImageAsync(id))),
            new NavigationAction(localizer.Get("Collections_ResetCover"), new AsyncRelayCommand(() => cover.ResetAsync(id))),
        ];
    }
}
