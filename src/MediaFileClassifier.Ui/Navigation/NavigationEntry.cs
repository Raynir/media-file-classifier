using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Collections;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Browsing;

namespace MediaFileClassifier.Ui.Navigation;

/// <summary>
/// An entry of the navigation panel (E13-S02-T01): a label, an icon, a live count and the browser scope it selects.
/// An entry can have children, loaded the first time it's expanded, such as a folder's subfolders.
/// </summary>
public sealed partial class NavigationEntry : NavigationNode
{
    private readonly Func<CancellationToken, Task<IReadOnlyList<NavigationEntry>>>? loadChildren;
    private Task? loading;
    private Geometry? icon;
    private ThumbnailLease? coverLease;
    private ThumbnailLease? toolTipLease;

    /// <summary>
    /// Initializes a new instance of the <see cref="NavigationEntry"/> class.
    /// </summary>
    /// <param name="key">Identifies the entry within its parent, so it keeps its state when the entries are refreshed.</param>
    /// <param name="label">The text shown.</param>
    /// <param name="iconKey">The resource key of its icon.</param>
    /// <param name="scope">The browser scope it selects, or <c>null</c> for an entry that can't be selected.</param>
    /// <param name="loadChildren">Loads its children, or <c>null</c> for an entry without any.</param>
    public NavigationEntry(
        string key,
        string label,
        string iconKey,
        BrowseScope? scope,
        Func<CancellationToken, Task<IReadOnlyList<NavigationEntry>>>? loadChildren = null)
    {
        Key = key;
        Label = label;
        IconKey = iconKey;
        Scope = scope;
        this.loadChildren = loadChildren;
        if (loadChildren is not null)
        {
            // Shows the expander until the children are known.
            Children.Add(Placeholder);
        }
    }

    /// <summary>
    /// Gets or sets what picking the entry does instead of scoping the media browser, e.g. opening a page in its
    /// place (E12-S05-T03). An entry with an action needs no scope.
    /// </summary>
    public Action? Open { get; init; }

    /// <summary>
    /// Gets a value indicating whether picking the entry selects it: it has a scope or an action.
    /// </summary>
    public bool IsSelectable => Scope is not null || Open is not null;

    /// <summary>
    /// Gets or sets a value indicating whether the count is hidden while it is 0.
    /// </summary>
    public bool HidesZeroCount { get; init; }

    /// <summary>
    /// Gets or sets the actions of the entry's context menu, e.g. Rename and Delete for a collection. Empty for none.
    /// </summary>
    public IReadOnlyList<NavigationAction> Actions { get; set; } = [];

    /// <summary>
    /// Gets or sets what dropping dragged media items on the entry does, e.g. adds them to a collection (E11-S02-T03),
    /// or <see langword="null"/> for an entry that doesn't accept them.
    /// </summary>
    public Func<ItemDragPayload, Task>? DropItems { get; set; }

    /// <summary>
    /// Gets or sets the text that says what a drop on the entry does, e.g. "Add 3 to Wedding", or <see langword="null"/>.
    /// </summary>
    public Func<ItemDragPayload, string>? DropHint { get; set; }

    /// <summary>
    /// Gets or sets the collection the entry stands for (E11-S04), or <see langword="null"/> for any other entry.
    /// </summary>
    public Id<Collection>? CollectionId { get; set; }

    /// <summary>
    /// Gets or sets the parent of the collection the entry stands for, or <see langword="null"/> at the top level.
    /// </summary>
    public Id<Collection>? ParentCollectionId { get; set; }

    /// <summary>
    /// Gets or sets what dropping a dragged collection on the entry does: it says what the drop does or why it is
    /// refused. <see langword="null"/> for an entry that doesn't take collections (E11-S04-T02).
    /// </summary>
    public Func<CollectionDragPayload, CollectionDropHint>? CollectionDropRule { get; set; }

    /// <summary>
    /// Gets or sets what dropping a dragged collection on the entry does, or <see langword="null"/>.
    /// </summary>
    public Func<CollectionDragPayload, Task>? DropCollection { get; set; }

    /// <summary>
    /// Gets or sets the tooltip that replaces the usual one, e.g. a parent collection's totals, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolTip), nameof(ToolTipContent))]
    public partial string? ToolTipText { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the entry is a collection with sub-collections, which the icon rail marks
    /// (E11-S04, D708).
    /// </summary>
    [ObservableProperty]
    public partial bool IsParent { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the dragged collection over the entry would be refused.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDropTarget))]
    public partial bool IsDropRefused { get; set; }

    /// <summary>
    /// Gets or sets the hint shown while dragged items are over the entry, or <see langword="null"/> when none are.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDropTarget), nameof(TrailingText))]
    public partial string? ActiveDropHint { get; set; }

    /// <summary>
    /// Gets a value indicating whether dragged items are over the entry and it would take them.
    /// </summary>
    public bool IsDropTarget => ActiveDropHint is not null && !IsDropRefused;

    /// <summary>
    /// Gets the text at the end of the row: the drop hint while items are dragged over it, else the count.
    /// </summary>
    public string? TrailingText => ActiveDropHint ?? CountText;

    /// <summary>
    /// Gets a value indicating whether the entry is a muted note, such as "No collections yet", not a place to go to.
    /// </summary>
    public bool IsMuted { get; init; }

    /// <summary>
    /// Gets how the label wraps: a muted note wraps, a name is trimmed.
    /// </summary>
    public TextWrapping LabelWrapping => IsMuted ? TextWrapping.Wrap : TextWrapping.NoWrap;

    /// <summary>
    /// Gets the entry shown while children load.
    /// </summary>
    public static NavigationEntry Placeholder { get; } = new(string.Empty, string.Empty, string.Empty, scope: null);

    /// <summary>
    /// Gets the key that identifies the entry within its parent.
    /// </summary>
    public string Key { get; }

    /// <summary>
    /// Gets the resource key of the icon.
    /// </summary>
    public string IconKey { get; private set; }

    /// <summary>
    /// Gets the icon geometry, or <c>null</c>.
    /// </summary>
    public Geometry? Icon => icon ??= IconKey.Length > 0 && Application.Current?.TryGetResource(IconKey, null, out var resource) == true
        ? resource as Geometry
        : null;

    /// <summary>
    /// Changes the icon, e.g. when a saved search was updated with another kind of search (E09-S09-T03).
    /// </summary>
    /// <param name="iconKey">The resource key of the new icon.</param>
    public void SetIcon(string iconKey)
    {
        ArgumentNullException.ThrowIfNull(iconKey);
        if (iconKey == IconKey)
        {
            return;
        }

        IconKey = iconKey;
        icon = null;
        OnPropertyChanged(nameof(Icon));
    }

    /// <summary>
    /// Gets or sets the picture shown in place of the icon, e.g. a collection's cover (E11-S03), or <see langword="null"/>
    /// for the icon. Set through <see cref="SetCover"/>, which keeps the bitmap alive.
    /// </summary>
    [ObservableProperty]
    public partial Bitmap? CoverImage { get; private set; }

    /// <summary>
    /// Gets the key of the cover shown, which changes when the picture does, or <see langword="null"/> for none.
    /// </summary>
    public string? CoverKey { get; private set; }

    /// <summary>
    /// Gets or sets the picture the tooltip shows above its text, e.g. the item of a "find similar" saved search
    /// (E09-S09-T03), or <see langword="null"/> for text alone. Set through <see cref="SetToolTipImage"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolTipContent))]
    public partial Bitmap? ToolTipImage { get; private set; }

    /// <summary>
    /// Gets the key of the tooltip's picture, which changes when the picture does, or <see langword="null"/> for none.
    /// </summary>
    public string? ToolTipImageKey { get; private set; }

    /// <summary>
    /// Shows a picture in the tooltip, and lets go of the one shown before.
    /// </summary>
    /// <param name="key">Identifies the picture; it changes when the picture does.</param>
    /// <param name="lease">The lease on the picture, or <see langword="null"/> for none.</param>
    public void SetToolTipImage(string? key, ThumbnailLease? lease)
    {
        var old = toolTipLease;
        toolTipLease = lease;
        ToolTipImageKey = key;
        ToolTipImage = lease?.Bitmap;
        old?.Dispose();
    }

    /// <summary>
    /// Shows a picture in place of the icon, and lets go of the one shown before.
    /// </summary>
    /// <param name="key">Identifies the picture; it changes when the picture does.</param>
    /// <param name="lease">The lease on the picture, or <see langword="null"/> for the icon.</param>
    public void SetCover(string? key, ThumbnailLease? lease)
    {
        var old = coverLease;
        coverLease = lease;
        CoverKey = key;
        CoverImage = lease?.Bitmap;
        old?.Dispose();
    }

    /// <summary>
    /// Gets or sets the browser scope it selects.
    /// </summary>
    [ObservableProperty]
    public partial BrowseScope? Scope { get; set; }

    /// <summary>
    /// Gets or sets the text shown.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolTip), nameof(ToolTipContent), nameof(AutomationName))]
    public partial string Label { get; set; }

    /// <summary>
    /// Gets or sets the name screen readers announce in place of the label, e.g. "Saved search Red cars, 12 items"
    /// (E09-S09-T03), or <see langword="null"/> for the label.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutomationName))]
    public partial string? AccessibleName { get; set; }

    /// <inheritdoc />
    public override string AutomationName => AccessibleName ?? Label;

    /// <summary>
    /// Gets or sets a longer description for the tooltip, e.g. a folder's full path, or <c>null</c> for the label.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolTip), nameof(ToolTipContent))]
    public partial string? Description { get; set; }

    /// <summary>
    /// Gets or sets the live count, or <c>null</c> when the entry has none.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText), nameof(TrailingText), nameof(ToolTip), nameof(ToolTipContent))]
    public partial int? Count { get; set; }

    /// <summary>
    /// Gets or sets what shows in place of a count that isn't known, e.g. "…" while a saved search is counted (E09-S09-T03),
    /// or <see langword="null"/> for nothing.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText), nameof(TrailingText), nameof(ToolTip), nameof(ToolTipContent))]
    public partial string? CountPlaceholder { get; set; }

    /// <summary>
    /// Gets the count as shown.
    /// </summary>
    public string? CountText => Count is { } count
        ? (count == 0 && HidesZeroCount ? null : Format.Number(count))
        : CountPlaceholder;

    /// <summary>
    /// Gets or sets a value indicating whether the entry's folder can't be reached (D025).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolTip), nameof(ToolTipContent))]
    public partial bool IsOffline { get; set; }

    /// <summary>
    /// Gets or sets the text that explains <see cref="IsOffline"/>, set by the entry's owner.
    /// </summary>
    public string? OfflineText { get; set; }

    /// <summary>
    /// Gets what the row's tooltip shows, or <see langword="null"/> when there is nothing to show, so no empty bubble opens.
    /// </summary>
    public NavigationToolTip? ToolTipContent => string.IsNullOrEmpty(ToolTip) && ToolTipImage is null ? null : new NavigationToolTip(ToolTip, ToolTipImage);

    /// <summary>
    /// Gets the tooltip: the description or label, the count, and the offline state.
    /// </summary>
    public string ToolTip => ToolTipText ?? string.Join(" · ", new[] { Description ?? Label, CountText, IsOffline ? OfflineText : null }.Where(part => !string.IsNullOrEmpty(part)));

    /// <summary>
    /// Gets or sets a value indicating whether the entry is the selected one.
    /// </summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>
    /// Gets the children, e.g. subfolders. Until they're loaded there's a <see cref="Placeholder"/>.
    /// </summary>
    public ObservableCollection<NavigationEntry> Children { get; } = [];

    /// <summary>
    /// Updates a list of entries to fresh ones, keeping the entries with the same key, so their expanded state,
    /// selection and loaded children stay.
    /// </summary>
    /// <param name="entries">The list shown.</param>
    /// <param name="fresh">The entries as they are now, in order.</param>
    public static void Merge(ObservableCollection<NavigationEntry> entries, IReadOnlyList<NavigationEntry> fresh)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(fresh);

        var keys = fresh.Select(entry => entry.Key).ToHashSet(StringComparer.Ordinal);
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            if (!keys.Contains(entries[i].Key))
            {
                entries.RemoveAt(i);
            }
        }

        for (var index = 0; index < fresh.Count; index++)
        {
            var entry = fresh[index];
            var existing = entries.FirstOrDefault(shown => shown.Key == entry.Key);
            if (existing is null)
            {
                entries.Insert(index, entry);
                continue;
            }

            existing.Label = entry.Label;
            existing.Description = entry.Description;
            existing.Count = entry.Count;
            existing.IsOffline = entry.IsOffline;
            existing.OfflineText = entry.OfflineText;
            existing.Scope = entry.Scope;
            existing.ToolTipText = entry.ToolTipText;
            var at = entries.IndexOf(existing);
            if (at != index)
            {
                entries.Move(at, index);
            }
        }
    }

    /// <summary>
    /// Loads the children again if they were loaded, and those of the expanded children, e.g. to update their counts.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the children are up to date.</returns>
    public async Task RefreshChildrenAsync(CancellationToken cancellationToken)
    {
        if (loadChildren is null || loading is null)
        {
            return;
        }

        await loading;

        Merge(Children, await loadChildren(cancellationToken));
        foreach (var child in Children.Where(child => child.IsExpanded).ToList())
        {
            await child.RefreshChildrenAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Finds this entry or one of its loaded descendants.
    /// </summary>
    /// <param name="match">The condition.</param>
    /// <returns>The first match, or <c>null</c>.</returns>
    public NavigationEntry? Find(Func<NavigationEntry, bool> match)
    {
        ArgumentNullException.ThrowIfNull(match);

        return match(this) ? this : Children.Select(child => child.Find(match)).FirstOrDefault(found => found is not null);
    }

    /// <summary>
    /// Loads the children now, e.g. when the entry is expanded.
    /// </summary>
    /// <returns>A task that completes when they're loaded.</returns>
    public Task LoadChildrenAsync() => loadChildren is null ? Task.CompletedTask : loading ??= LoadAsync(loadChildren);

    private async Task LoadAsync(Func<CancellationToken, Task<IReadOnlyList<NavigationEntry>>> load)
    {
        IReadOnlyList<NavigationEntry> children;
        try
        {
            children = await load(CancellationToken.None);
        }
        catch
        {
            // Expanding again tries again.
            loading = null;
            throw;
        }

        Children.Clear();
        foreach (var child in children)
        {
            Children.Add(child);
        }
    }

    /// <inheritdoc />
    protected override void OnExpandedChanged(bool value)
    {
        if (value)
        {
            _ = LoadChildrenAsync();
        }
    }
}

/// <summary>
/// What a navigation row's tooltip shows: its text, and a picture above it for e.g. a "find similar" saved search.
/// </summary>
/// <param name="Text">The text.</param>
/// <param name="Image">The picture, or <see langword="null"/> for text alone.</param>
public sealed record NavigationToolTip(string Text, Bitmap? Image);
