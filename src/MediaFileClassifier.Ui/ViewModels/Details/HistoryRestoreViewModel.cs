using CommunityToolkit.Mvvm.Input;

namespace MediaFileClassifier.Ui.ViewModels.Details;

/// <summary>
/// One value the restore popup lists.
/// </summary>
/// <param name="Label">The field's name.</param>
/// <param name="After">What it shows after the restore.</param>
public sealed record HistoryRestoreRow(string Label, string After);

/// <summary>
/// The popup at a History tab's Restore button (E07-S07, section 4): first about unsaved changes of the same values, if
/// there are any, then what the restore changes.
/// </summary>
public sealed partial class HistoryRestoreViewModel : ViewModelBase
{
    private readonly Action confirm;
    private readonly Action cancel;
    private readonly Action save;
    private readonly Action discard;

    /// <summary>
    /// Initializes a new instance of the <see cref="HistoryRestoreViewModel"/> class.
    /// </summary>
    /// <param name="confirm">Restores, after the question.</param>
    /// <param name="cancel">Closes the popup.</param>
    /// <param name="save">Saves the unsaved changes and asks on.</param>
    /// <param name="discard">Drops the unsaved changes and asks on.</param>
    public HistoryRestoreViewModel(Action confirm, Action cancel, Action? save = null, Action? discard = null)
    {
        this.confirm = confirm;
        this.cancel = cancel;
        this.save = save ?? (() => { });
        this.discard = discard ?? (() => { });
    }

    /// <summary>
    /// Gets a value indicating whether the popup asks about unsaved changes.
    /// </summary>
    public bool IsUnsaved { get; init; }

    /// <summary>
    /// Gets a value indicating whether the popup asks about the restore.
    /// </summary>
    public bool IsQuestion => !IsUnsaved;

    /// <summary>
    /// Gets the question, or the line about unsaved changes.
    /// </summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether the popup is about one value.
    /// </summary>
    public bool IsSingle { get; init; }

    /// <summary>
    /// Gets a value indicating whether the popup lists several values.
    /// </summary>
    public bool IsList => IsQuestion && !IsSingle;

    /// <summary>
    /// Gets what the one value shows now.
    /// </summary>
    public string Now { get; init; } = string.Empty;

    /// <summary>
    /// Gets the source of <see cref="Now"/>, or <see langword="null"/>.
    /// </summary>
    public string? NowSource { get; init; }

    /// <summary>
    /// Gets what the one value shows after the restore.
    /// </summary>
    public string After { get; init; } = string.Empty;

    /// <summary>
    /// Gets the source of <see cref="After"/>, or <see langword="null"/>.
    /// </summary>
    public string? AfterSource { get; init; }

    /// <summary>
    /// Gets what becomes of the one value: it follows the AI or the file again, or it's the user's own.
    /// </summary>
    public string? Outcome { get; init; }

    /// <summary>
    /// Gets the line above the list: when the values were as they will be again.
    /// </summary>
    public string Intro { get; init; } = string.Empty;

    /// <summary>
    /// Gets the listed values.
    /// </summary>
    public IReadOnlyList<HistoryRestoreRow> Rows { get; init; } = [];

    /// <summary>
    /// Gets the warning that later changes go back too, or <see langword="null"/>.
    /// </summary>
    public string? ChangedSince { get; init; }

    /// <summary>
    /// Gets the line about values that can't be restored, or <see langword="null"/>.
    /// </summary>
    public string? Unavailable { get; init; }

    /// <summary>
    /// Gets a value indicating whether the current value's source shows.
    /// </summary>
    public bool HasNowSource => NowSource is not null;

    /// <summary>
    /// Gets a value indicating whether the restored value's source shows.
    /// </summary>
    public bool HasAfterSource => AfterSource is not null;

    /// <summary>
    /// Gets a value indicating whether the outcome line shows.
    /// </summary>
    public bool HasOutcome => Outcome is not null;

    /// <summary>
    /// Gets a value indicating whether the warning shows.
    /// </summary>
    public bool HasChangedSince => ChangedSince is not null;

    /// <summary>
    /// Gets a value indicating whether the line about values that can't be restored shows.
    /// </summary>
    public bool HasUnavailable => Unavailable is not null;

    [RelayCommand]
    private void Confirm() => confirm();

    [RelayCommand]
    private void Cancel() => cancel();

    [RelayCommand]
    private void Save() => save();

    [RelayCommand]
    private void Discard() => discard();
}
