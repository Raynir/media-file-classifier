using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.ViewModels.Collections;

/// <summary>
/// The dialog that names a collection, for New collection and Rename (E11-S02-T02, D689): the name is trimmed, 1 to
/// 100 characters and unique among the siblings, ignoring case. A name that breaks the rule shows an error under the
/// field after a short pause and disables the primary button at once.
/// </summary>
public sealed partial class CollectionNameViewModel : ViewModelBase
{
    /// <summary>
    /// How long the error waits after the last keystroke.
    /// </summary>
    public static readonly TimeSpan ErrorDelay = TimeSpan.FromMilliseconds(250);

    private readonly Localizer localizer;
    private readonly IReadOnlyList<string> siblings;
    private readonly Func<string, Task<CollectionNameError?>> save;
    private readonly TimeSpan errorDelay;
    private readonly TimeProvider clock;
    private CancellationTokenSource? pause;

    /// <summary>
    /// Initializes a new instance of the <see cref="CollectionNameViewModel"/> class.
    /// </summary>
    /// <param name="isRename"><see langword="true"/> to rename a collection, <see langword="false"/> to create one.</param>
    /// <param name="initialName">The current name when renaming, otherwise empty.</param>
    /// <param name="siblings">The names that are taken, not counting the collection being renamed.</param>
    /// <param name="save">Saves the name and returns what is wrong with it, or <see langword="null"/> when it is saved. It
    /// may throw when the library can't be written.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="errorDelay">How long the error waits after the last keystroke, or <see langword="null"/> for
    /// <see cref="ErrorDelay"/>.</param>
    /// <param name="parentName">The name of the collection a new one is created in (E11-S04), or <see langword="null"/>
    /// for a top-level one.</param>
    /// <param name="clock">Times the error delay, or <see langword="null"/> for the system clock.</param>
    public CollectionNameViewModel(
        bool isRename,
        string initialName,
        IReadOnlyList<string> siblings,
        Func<string, Task<CollectionNameError?>> save,
        Localizer localizer,
        TimeSpan? errorDelay = null,
        string? parentName = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(siblings);
        ArgumentNullException.ThrowIfNull(save);
        ArgumentNullException.ThrowIfNull(localizer);

        this.siblings = siblings;
        this.save = save;
        this.localizer = localizer;
        this.errorDelay = errorDelay ?? ErrorDelay;
        this.clock = clock ?? TimeProvider.System;
        Title = parentName is not null && !isRename
            ? localizer.Format("CollectionName_TitleNewSub", parentName)
            : localizer[isRename ? "CollectionName_TitleRename" : "CollectionName_TitleNew"];
        ConfirmLabel = localizer[isRename ? "CollectionName_Rename" : "CollectionName_Create"];
        IsRename = isRename;
        Name = initialName;
    }

    /// <summary>
    /// Raised when the dialog is done: <see langword="true"/> when the name was saved.
    /// </summary>
    public event EventHandler<bool>? Answered;

    /// <summary>
    /// Gets the dialog title.
    /// </summary>
    public string Title { get; }

    /// <summary>
    /// Gets the text of the primary button.
    /// </summary>
    public string ConfirmLabel { get; }

    /// <summary>
    /// Gets a value indicating whether a collection is renamed, so the name starts selected.
    /// </summary>
    public bool IsRename { get; }

    /// <summary>
    /// Gets the name that was saved, trimmed, once <see cref="Answered"/> raised with <see langword="true"/>.
    /// </summary>
    public string? SavedName { get; private set; }

    /// <summary>
    /// Gets or sets the name typed.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial string Name { get; set; }

    /// <summary>
    /// Gets the error under the field: the rule the name breaks, or why saving failed. Empty when there is none.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string Error { get; private set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether an error shows.
    /// </summary>
    public bool HasError => Error.Length > 0;

    /// <summary>
    /// Gets a value indicating whether the name follows the rule and nothing is being saved, so the primary button is
    /// enabled.
    /// </summary>
    public bool IsValid => Check(Name) is null && !IsSaving;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial bool IsSaving { get; private set; }

    partial void OnNameChanged(string value)
    {
        pause?.Cancel();
        pause?.Dispose();
        pause = null;
        if (Check(value) is null || errorDelay <= TimeSpan.Zero)
        {
            ShowError(value);
            return;
        }

        var source = pause = new CancellationTokenSource();
        _ = ShowErrorLaterAsync(value, source.Token);
    }

    private async Task ShowErrorLaterAsync(string value, CancellationToken token)
    {
        try
        {
            await Task.Delay(errorDelay, clock, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        ShowError(value);
    }

    // An empty field isn't an error until the user has typed in it.
    private void ShowError(string value) =>
        Error = Check(value) is { } error && (value.Length > 0 || error != CollectionNameError.Blank) ? Describe(error, value.Trim()) : string.Empty;

    private CollectionNameError? Check(string value)
    {
        if (Collection.CheckName(value) is { } error)
        {
            return error;
        }

        return siblings.Any(sibling => Collection.IsSameName(sibling, value)) ? CollectionNameError.Taken : null;
    }

    private string Describe(CollectionNameError error, string name) => error switch
    {
        CollectionNameError.Blank => localizer["CollectionName_Blank"],
        CollectionNameError.TooLong => localizer["CollectionName_TooLong"],
        _ => localizer.Format("CollectionName_Taken", name),
    };

    [RelayCommand(CanExecute = nameof(IsValid))]
    private async Task ConfirmAsync()
    {
        IsSaving = true;
        try
        {
            if (await save(Name) is { } error)
            {
                // Another window may have taken the name since the dialog opened.
                Error = Describe(error, Name.Trim());
                return;
            }

            SavedName = Name.Trim();
            Answered?.Invoke(this, true);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Error = localizer.Format("CollectionName_SaveFailed", exception.Message);
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    private void Cancel() => Answered?.Invoke(this, false);
}
