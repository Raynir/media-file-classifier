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

    /// <summary>
    /// Initializes a new instance of the <see cref="CollectionNavigation"/> class.
    /// </summary>
    /// <param name="sender">Sends the collection query.</param>
    /// <param name="manager">Creates, renames and deletes collections.</param>
    /// <param name="localizer">UI strings.</param>
    public CollectionNavigation(ISender sender, CollectionManager manager, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(localizer);

        this.sender = sender;
        this.manager = manager;
        this.localizer = localizer;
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
    }

    private NavigationEntry ToEntry(CollectionSummary summary)
    {
        var entry = new NavigationEntry(summary.Id.ToString(), summary.Name, "Icon.Collection", new CollectionScope(summary.Id))
        {
            Count = summary.ItemCount,
        };
        var id = summary.Id;
        entry.Actions =
        [
            new NavigationAction(localizer.Get("Collections_Open"), new RelayCommand(() => manager.Open(entry))),
            new NavigationAction(localizer.Get("Collections_Rename"), new AsyncRelayCommand(() => manager.RenameAsync(id, entry.Label)), Key.F2),
            new NavigationAction(localizer.Get("Collections_Delete"), new AsyncRelayCommand(() => manager.DeleteAsync(id, entry.Label, entry.Count ?? 0)), Key.Delete),
        ];
        return entry;
    }
}
