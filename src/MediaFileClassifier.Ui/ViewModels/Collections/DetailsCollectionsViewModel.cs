using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Collections;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Collections.GetCollections;
using MediaFileClassifier.UseCases.Collections.GetItemCollections;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Collections;

/// <summary>
/// The Collections section of the details panel's Overview tab (E11-S02-T04, D696): the collections of the selected item
/// as chips with a remove button, and a flyout that adds the selection to more of them. Changes apply at once through
/// <see cref="CollectionMembership"/>, so they are not part of the metadata draft or its unsaved-changes guard. With
/// several items selected, a collection that holds only some of them is muted with a count such as "2/5". Use it on
/// the UI thread.
/// </summary>
public sealed partial class DetailsCollectionsViewModel : ViewModelBase, IDisposable
{
    private readonly CollectionMembership membership;
    private readonly SelectionModel selection;
    private readonly ISender sender;
    private readonly Localizer localizer;
    private readonly ILogger logger;
    private IReadOnlyList<Id<MediaItem>> itemIds = [];
    private List<DetailsCollectionRow> allRows = [];
    private int version;
    private bool isFlyoutOpen;

    /// <summary>
    /// Initializes a new instance of the <see cref="DetailsCollectionsViewModel"/> class.
    /// </summary>
    /// <param name="membership">Changes the memberships.</param>
    /// <param name="selection">The media browser's selection, which the section shows.</param>
    /// <param name="sender">Sends the collection queries.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="logger">Logs a refresh that failed.</param>
    public DetailsCollectionsViewModel(
        CollectionMembership membership,
        SelectionModel selection,
        ISender sender,
        Localizer localizer,
        ILogger<DetailsCollectionsViewModel>? logger = null)
    {
        this.membership = membership;
        this.selection = selection;
        this.sender = sender;
        this.localizer = localizer;
        this.logger = logger ?? NullLogger<DetailsCollectionsViewModel>.Instance;
        selection.Changed += OnSelectionChanged;
    }

    /// <summary>
    /// Gets the chips: the collections that hold at least one of the selected items, A to Z.
    /// </summary>
    public ObservableCollection<CollectionChipViewModel> Chips { get; } = [];

    /// <summary>
    /// Gets the rows of the add flyout that match <see cref="Search"/>.
    /// </summary>
    public ObservableCollection<DetailsCollectionRow> Rows { get; } = [];

    /// <summary>
    /// Gets a value indicating whether there is a selection to show collections for.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoChips))]
    public partial bool HasItems { get; private set; }

    /// <summary>
    /// Gets or sets the text the flyout's rows are filtered by.
    /// </summary>
    [ObservableProperty]
    public partial string Search { get; set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether the flyout has no row for the search text.
    /// </summary>
    public bool HasNoMatch => Rows.Count == 0;

    /// <summary>
    /// Gets a value indicating whether the selected items are in no collection.
    /// </summary>
    public bool HasNoChips => HasItems && Chips.Count == 0;

    /// <summary>
    /// Shows the collections of the current selection again. Overlapping calls end with the newest.
    /// </summary>
    /// <returns>A task that completes when the chips are updated.</returns>
    public async Task RefreshAsync()
    {
        var current = ++version;
        try
        {
            var ids = selection.Count == 0 ? [] : await membership.SelectedIdsAsync();
            var held = ids.Count == 0 ? [] : await sender.Send(new GetItemCollectionsQuery(ids));
            if (current != version)
            {
                return;
            }

            itemIds = ids;
            HasItems = ids.Count > 0;
            Chips.Clear();
            foreach (var item in held.OrderBy(item => item.Collection.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                Chips.Add(new CollectionChipViewModel(item, ids.Count, () => RemoveAsync(item), localizer));
            }

            OnPropertyChanged(nameof(HasNoChips));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            // E.g. the library closed meanwhile; the next change shows the right thing.
            LogRefreshFailed(ex);
        }
    }

    /// <summary>
    /// Asks for a refresh without waiting, e.g. when the collections or their members changed elsewhere.
    /// </summary>
    public void RequestRefresh()
    {
        _ = RefreshAsync();
        if (isFlyoutOpen)
        {
            _ = LoadRowsAsync();
        }
    }

    /// <summary>
    /// Fills the flyout with every collection and what the selection holds of each.
    /// </summary>
    /// <returns>A task that completes when the rows are ready.</returns>
    public async Task LoadRowsAsync()
    {
        isFlyoutOpen = true;
        try
        {
            var ids = itemIds;
            if (ids.Count == 0)
            {
                return;
            }

            var all = await sender.Send(new GetCollectionsQuery());
            var held = (await sender.Send(new GetItemCollectionsQuery(ids))).ToDictionary(item => item.Collection.Id, item => item.MemberCount);
            allRows = [.. all.Select(collection => new DetailsCollectionRow(new CollectionChoice(collection, held.GetValueOrDefault(collection.Id), ids.Count), this, localizer))];
            ApplySearch();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            LogRefreshFailed(ex);
        }
    }

    /// <summary>
    /// Tells the view-model that the flyout closed, so changes elsewhere no longer reload its rows.
    /// </summary>
    public void FlyoutClosed()
    {
        isFlyoutOpen = false;
        Search = string.Empty;
    }

    /// <inheritdoc />
    public void Dispose() => selection.Changed -= OnSelectionChanged;

    internal async Task ToggleAsync(DetailsCollectionRow row)
    {
        await membership.ToggleAsync(row.Choice, itemIds);
        await RefreshAsync();
        await LoadRowsAsync();
    }

    partial void OnSearchChanged(string value) => ApplySearch();

    private void ApplySearch()
    {
        var text = Search.Trim();
        Rows.Clear();
        foreach (var row in allRows.Where(row => text.Length == 0 || row.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)))
        {
            Rows.Add(row);
        }

        OnPropertyChanged(nameof(HasNoMatch));
    }

    private async Task RemoveAsync(ItemCollection held)
    {
        await membership.RemoveAsync(held.Collection.Id, held.Collection.Name, itemIds);
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task NewCollectionAsync()
    {
        await membership.AddToNewAsync(itemIds);
        await RefreshAsync();
    }

    private void OnSelectionChanged(object? sender, EventArgs e) => _ = RefreshAsync();

    private void LogRefreshFailed(Exception exception) =>
        logger.LogWarning(exception, "Couldn't show the collections of the selection");
}

/// <summary>
/// A chip of the details panel's Collections section: a collection that holds some or all of the selected items.
/// </summary>
public sealed partial class CollectionChipViewModel : ObservableObject
{
    private readonly Func<Task> remove;

    /// <summary>
    /// Initializes a new instance of the <see cref="CollectionChipViewModel"/> class.
    /// </summary>
    /// <param name="held">The collection and how many of the selected items it holds.</param>
    /// <param name="total">How many items are selected.</param>
    /// <param name="remove">Takes the selected items out of the collection.</param>
    /// <param name="localizer">UI strings.</param>
    public CollectionChipViewModel(ItemCollection held, int total, Func<Task> remove, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(localizer);

        this.remove = remove;
        Name = held.Collection.Name;
        IsPartial = held.MemberCount < total;
        CountText = IsPartial ? $"{Format.Number(held.MemberCount)}/{Format.Number(total)}" : null;
        AccessibleName = IsPartial ? localizer.Format("DetailsCollections_ChipPartial", Name, CountText!) : Name;
        RemoveTip = localizer.Format("DetailsCollections_Remove", Name);
    }

    /// <summary>
    /// Gets the collection's name.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets a value indicating whether only some of the selected items are in the collection.
    /// </summary>
    public bool IsPartial { get; }

    /// <summary>
    /// Gets the "2/5" mark of a partly shared collection, or <see langword="null"/> when all items are in it.
    /// </summary>
    public string? CountText { get; }

    /// <summary>
    /// Gets the text a screen reader says for the chip.
    /// </summary>
    public string AccessibleName { get; }

    /// <summary>
    /// Gets the tooltip and accessible name of the remove button.
    /// </summary>
    public string RemoveTip { get; }

    [RelayCommand]
    private Task RemoveAsync() => remove();
}

/// <summary>
/// A row of the Collections section's add flyout: one collection with a check for the selection's membership.
/// </summary>
public sealed class DetailsCollectionRow
{
    private readonly DetailsCollectionsViewModel owner;

    /// <summary>
    /// Initializes a new instance of the <see cref="DetailsCollectionRow"/> class.
    /// </summary>
    /// <param name="choice">The collection with how many selected items it holds.</param>
    /// <param name="owner">The section.</param>
    /// <param name="localizer">UI strings.</param>
    internal DetailsCollectionRow(CollectionChoice choice, DetailsCollectionsViewModel owner, Localizer localizer)
    {
        Choice = choice;
        this.owner = owner;
        AccessibleName = localizer.Format("CollectionPicker_RowName", Name, localizer["CollectionPicker_State_" + choice.State]);
        ToggleCommand = new AsyncRelayCommand(() => this.owner.ToggleAsync(this));
    }

    /// <summary>
    /// Gets the collection and its membership.
    /// </summary>
    public CollectionChoice Choice { get; }

    /// <summary>
    /// Gets the collection's name.
    /// </summary>
    public string Name => Choice.Collection.Name;

    /// <summary>
    /// Gets how many items the collection holds.
    /// </summary>
    public string CountText => Format.Number(Choice.Collection.ItemCount);

    /// <summary>
    /// Gets a value indicating whether the collection holds all selected items.
    /// </summary>
    public bool IsAll => Choice.State == MembershipState.All;

    /// <summary>
    /// Gets a value indicating whether the collection holds some of the selected items.
    /// </summary>
    public bool IsSome => Choice.State == MembershipState.Some;

    /// <summary>
    /// Gets the text a screen reader says for the row.
    /// </summary>
    public string AccessibleName { get; }

    /// <summary>
    /// Gets the command that adds the selection, or takes it out when the collection holds all of it.
    /// </summary>
    public IAsyncRelayCommand ToggleCommand { get; }
}
