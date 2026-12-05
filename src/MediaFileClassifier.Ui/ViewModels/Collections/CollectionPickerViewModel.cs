using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Collections;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.ViewModels.Collections;

/// <summary>
/// The "More collections…" picker (E11-S02-T03, D695): every collection with a check that is on when all the selected
/// items are in it and half on when some are, and a search box. Clicking a row ticks it, or unticks it when it was
/// fully ticked; OK applies every change at once.
/// </summary>
public sealed partial class CollectionPickerViewModel : ViewModelBase
{
    private readonly List<CollectionPickerRow> all;

    /// <summary>
    /// Initializes a new instance of the <see cref="CollectionPickerViewModel"/> class.
    /// </summary>
    /// <param name="choices">The collections, in the order shown.</param>
    /// <param name="localizer">UI strings.</param>
    public CollectionPickerViewModel(IReadOnlyList<CollectionChoice> choices, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(choices);
        ArgumentNullException.ThrowIfNull(localizer);

        all = [.. choices.Select(choice => new CollectionPickerRow(choice, localizer))];
        Rows = new ObservableCollection<CollectionPickerRow>(all);
        Title = localizer["CollectionPicker_Title"];
    }

    /// <summary>
    /// Raised when the user chose: <see langword="true"/> for OK.
    /// </summary>
    public event EventHandler<bool>? Answered;

    /// <summary>
    /// Gets the window title.
    /// </summary>
    public string Title { get; }

    /// <summary>
    /// Gets the collections that match the search.
    /// </summary>
    public ObservableCollection<CollectionPickerRow> Rows { get; }

    /// <summary>
    /// Gets or sets the text to search the names for.
    /// </summary>
    [ObservableProperty]
    public partial string Search { get; set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether the search matches nothing.
    /// </summary>
    public bool HasNoMatch => Rows.Count == 0;

    /// <summary>
    /// Gets the collections to add the items to and to remove them from, as the user set the checks.
    /// </summary>
    public (IReadOnlyList<CollectionSummary> Add, IReadOnlyList<CollectionSummary> Remove) Changes => (
        [.. all.Where(row => row.State == MembershipState.All && row.Choice.State != MembershipState.All).Select(row => row.Choice.Collection)],
        [.. all.Where(row => row.State == MembershipState.None && row.Choice.State != MembershipState.None).Select(row => row.Choice.Collection)]);

    partial void OnSearchChanged(string value)
    {
        var text = value.Trim();
        var shown = all.Where(row => text.Length == 0 || row.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)).ToList();
        for (var index = Rows.Count - 1; index >= 0; index--)
        {
            if (!shown.Contains(Rows[index]))
            {
                Rows.RemoveAt(index);
            }
        }

        for (var index = 0; index < shown.Count; index++)
        {
            if (index >= Rows.Count || !ReferenceEquals(Rows[index], shown[index]))
            {
                Rows.Insert(index, shown[index]);
            }
        }

        OnPropertyChanged(nameof(HasNoMatch));
    }

    [RelayCommand]
    private void Ok() => Answered?.Invoke(this, true);

    [RelayCommand]
    private void Cancel() => Answered?.Invoke(this, false);
}

/// <summary>
/// One collection of the picker with its check.
/// </summary>
public sealed partial class CollectionPickerRow : ObservableObject
{
    private readonly Localizer localizer;

    /// <summary>
    /// Initializes a new instance of the <see cref="CollectionPickerRow"/> class.
    /// </summary>
    /// <param name="choice">The collection and how many of the items it holds.</param>
    /// <param name="localizer">UI strings.</param>
    public CollectionPickerRow(CollectionChoice choice, Localizer localizer)
    {
        Choice = choice;
        this.localizer = localizer;
        State = choice.State;
    }

    /// <summary>
    /// Gets the collection and its membership when the picker opened.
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
    /// Gets the check now.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAll), nameof(IsSome), nameof(AccessibleName))]
    public partial MembershipState State { get; private set; }

    /// <summary>
    /// Gets a value indicating whether every item is ticked in.
    /// </summary>
    public bool IsAll => State == MembershipState.All;

    /// <summary>
    /// Gets a value indicating whether some items are in it, which the check shows half on.
    /// </summary>
    public bool IsSome => State == MembershipState.Some;

    /// <summary>
    /// Gets the name a screen reader says: the collection and its check.
    /// </summary>
    public string AccessibleName => localizer.Format("CollectionPicker_RowName", Name, localizer["CollectionPicker_State_" + State]);

    /// <summary>
    /// Ticks the row, or unticks it when every item was in it.
    /// </summary>
    [RelayCommand]
    public void Toggle() => State = State == MembershipState.All ? MembershipState.None : MembershipState.All;
}
