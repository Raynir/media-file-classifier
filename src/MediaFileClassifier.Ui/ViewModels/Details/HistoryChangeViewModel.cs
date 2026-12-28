using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.History;

namespace MediaFileClassifier.Ui.ViewModels.Details;

/// <summary>
/// One changed value of a history entry, as a card shows it. The tags of a change are one row.
/// </summary>
/// <param name="Label">The field's name.</param>
/// <param name="Was">The value before, or <see langword="null"/> for the tags.</param>
/// <param name="Now">The value the change left, or <see langword="null"/> for the tags and where the history can't tell.</param>
/// <param name="WasSource">The source of <paramref name="Was"/>, only when both read the same (DNEW-584).</param>
/// <param name="NowSource">The source of <paramref name="Now"/>, only when both read the same.</param>
/// <param name="Tags">The tags with their signs, or <see langword="null"/> for a field.</param>
/// <param name="Blocked">Why there's no Restore button, or <see langword="null"/> when there is one.</param>
/// <param name="Target">What the row's Restore puts back, or <see langword="null"/> when it can't.</param>
/// <param name="RestoreName">The Restore button's accessible name.</param>
/// <param name="AutomationName">The row's accessible name.</param>
public sealed record HistoryRowViewModel(
    string Label,
    string? Was,
    string? Now,
    string? WasSource,
    string? NowSource,
    string? Tags,
    string? Blocked,
    HistoryRestoreTarget? Target,
    string RestoreName,
    string AutomationName)
{
    /// <summary>
    /// Gets a value indicating whether the row can be restored.
    /// </summary>
    public bool CanRestore => Target is not null;

    /// <summary>
    /// Gets a value indicating whether the row shows tags.
    /// </summary>
    public bool IsTags => Tags is not null;

    /// <summary>
    /// Gets a value indicating whether the row shows the value before.
    /// </summary>
    public bool HasWas => Was is not null;

    /// <summary>
    /// Gets a value indicating whether the row shows the value after.
    /// </summary>
    public bool HasNow => Now is not null;

    /// <summary>
    /// Gets a value indicating whether the value before shows its source.
    /// </summary>
    public bool HasWasSource => WasSource is not null;

    /// <summary>
    /// Gets a value indicating whether the value after shows its source.
    /// </summary>
    public bool HasNowSource => NowSource is not null;
}

/// <summary>
/// One operation's card in the History tab.
/// </summary>
public sealed partial class HistoryChangeViewModel : ViewModelBase
{
    /// <summary>
    /// The number of rows a closed card shows.
    /// </summary>
    public const int ClosedRows = 3;

    /// <summary>
    /// Initializes a new instance of the <see cref="HistoryChangeViewModel"/> class.
    /// </summary>
    /// <param name="operationId">The operation.</param>
    public HistoryChangeViewModel(Domain.Identity.Id<MetadataOperation> operationId) => OperationId = operationId;

    /// <summary>
    /// Gets the operation.
    /// </summary>
    public Domain.Identity.Id<MetadataOperation> OperationId { get; }

    /// <summary>
    /// Gets the entry the card shows.
    /// </summary>
    public ItemHistoryEntry? Entry { get; internal set; }

    /// <summary>
    /// Gets or sets the day header above the card, or <see langword="null"/> when the card above has the same day.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDay))]
    public partial string? Day { get; set; }

    /// <summary>
    /// Gets a value indicating whether a day header shows.
    /// </summary>
    public bool HasDay => Day is not null;

    /// <summary>
    /// Gets or sets the title.
    /// </summary>
    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the model of a later analysis.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasModel))]
    public partial string? Model { get; set; }

    /// <summary>
    /// Gets a value indicating whether the model shows.
    /// </summary>
    public bool HasModel => Model is not null;

    /// <summary>
    /// Gets or sets the resource key of the icon.
    /// </summary>
    [ObservableProperty]
    public partial string IconKey { get; set; } = "Icon.History";

    /// <summary>
    /// Gets or sets the time of day.
    /// </summary>
    [ObservableProperty]
    public partial string Time { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the card's accessible name.
    /// </summary>
    [ObservableProperty]
    public partial string AutomationName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets all rows.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleRows), nameof(HasMore), nameof(CanRestoreAll))]
    public partial IReadOnlyList<HistoryRowViewModel> Rows { get; set; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether all rows show.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleRows))]
    public partial bool IsOpen { get; set; }

    /// <summary>
    /// Gets or sets the text of the button that opens and closes the card.
    /// </summary>
    [ObservableProperty]
    public partial string MoreText { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the "Restore all" button's accessible name.
    /// </summary>
    [ObservableProperty]
    public partial string RestoreAllName { get; set; } = string.Empty;

    /// <summary>
    /// Gets the rows the card shows.
    /// </summary>
    public IReadOnlyList<HistoryRowViewModel> VisibleRows => IsOpen || !HasMore ? Rows : [.. Rows.Take(ClosedRows)];

    /// <summary>
    /// Gets a value indicating whether the card has more rows than a closed one shows.
    /// </summary>
    public bool HasMore => Rows.Count > ClosedRows;

    /// <summary>
    /// Gets a value indicating whether "Restore all" shows: a change of two or more rows with something to restore.
    /// </summary>
    public bool CanRestoreAll => Rows.Count > 1 && Rows.Any(row => row.CanRestore);
}
