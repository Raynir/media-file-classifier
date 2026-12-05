using Avalonia.Input;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Collections.GetCollections;
using MediatR;

namespace MediaFileClassifier.Ui.Collections;

/// <summary>
/// The Collections section of the navigation panel (E11-S02-T02, spec 2.3): a flat list of the collections, A–Z, with their
/// item counts, between Library and Folders. The header has New collection, and an entry's context menu has Open, Rename and
/// Delete. Picking an entry browses the collection's items.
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
    private readonly CollectionCovers? covers;

    /// <summary>
    /// Initializes a new instance of the <see cref="CollectionNavigation"/> class.
    /// </summary>
    /// <param name="sender">Sends the collection query.</param>
    /// <param name="manager">Creates, renames and deletes collections.</param>
    /// <param name="membership">Adds the items dropped on a collection.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="covers">Shows the collections' covers, or <see langword="null"/> to keep the icons.</param>
    public CollectionNavigation(ISender sender, CollectionManager manager, CollectionMembership membership, Localizer localizer, CollectionCovers? covers = null)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(membership);
        ArgumentNullException.ThrowIfNull(localizer);

        this.sender = sender;
        this.manager = manager;
        this.membership = membership;
        this.localizer = localizer;
        this.covers = covers;
        var create = new AsyncRelayCommand(() => manager.CreateAsync());
        Section = new NavigationSection(SectionKey, localizer.Get("Navigation_Collections"), order: 50)
        {
            Action = create,
            ActionLabel = localizer.Get("Collections_New"),
            ActionIconKey = "Icon.Add",
            Actions = [new NavigationAction(localizer.Get("Collections_NewEllipsis"), create)],
        };
    }

    /// <inheritdoc />
    public NavigationSection Section { get; }

    /// <inheritdoc />
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var collections = await sender.Send(new GetCollectionsQuery(), cancellationToken);
        var fresh = collections.Count == 0
            ? [new NavigationEntry(EmptyKey, localizer.Get("Collections_Empty"), string.Empty, scope: null) { IsMuted = true }]
            : collections.Select(ToEntry).ToList();
        NavigationEntry.Merge(Section.Entries, fresh);
        if (covers is not null)
        {
            await covers.ApplyAsync(Section.Entries, cancellationToken);
        }
    }

    private NavigationEntry ToEntry(CollectionSummary summary)
    {
        var entry = new NavigationEntry(summary.Id.ToString(), summary.Name, "Icon.Collection", new CollectionScope(summary.Id))
        {
            Count = summary.ItemCount,
        };
        var id = summary.Id;

        // Dropped items are only added, never moved (D697); the label is read when it happens, so a rename shows.
        entry.DropItems = payload => membership.DropAsync(id, entry.Label, payload);
        entry.DropHint = payload => membership.DropHint(entry.Label, payload);
        entry.Actions =
        [
            new NavigationAction(localizer.Get("Collections_Open"), new RelayCommand(() => manager.Open(entry))),
            .. CoverActions(entry),
            new NavigationAction(localizer.Get("Collections_Rename"), new AsyncRelayCommand(() => manager.RenameAsync(id, entry.Label)), Key.F2),
            new NavigationAction(localizer.Get("Collections_Delete"), new AsyncRelayCommand(() => manager.DeleteAsync(id, entry.Label)), Key.Delete),
        ];
        return entry;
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
