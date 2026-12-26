using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.ViewModels.Libraries;

/// <summary>
/// A library in the switcher's list (E02-S08): its row menu and, when it can't be opened, why and what to do about it.
/// </summary>
public sealed partial class LibrarySwitcherRowViewModel : ViewModelBase
{
    private readonly LibrarySwitcherViewModel switcher;
    private readonly Localizer localizer;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibrarySwitcherRowViewModel"/> class.
    /// </summary>
    /// <param name="library">The list entry. It counts as available until the check in the background says otherwise.</param>
    /// <param name="isOpen">Whether it is the open library.</param>
    /// <param name="switcher">Runs the row's commands.</param>
    /// <param name="localizer">UI strings.</param>
    public LibrarySwitcherRowViewModel(RecentLibrary library, bool isOpen, LibrarySwitcherViewModel switcher, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(library);

        this.switcher = switcher;
        this.localizer = localizer;
        Name = library.Name;
        Path = library.Path;
        IsOpen = isOpen;
        IsAvailable = true;
        MoreActionsName = localizer.Format("Switcher_MoreActions", Name);
    }

    /// <summary>Gets the library name.</summary>
    public string Name { get; }

    /// <summary>Gets the library folder.</summary>
    public string Path { get; }

    /// <summary>Gets a value indicating whether this is the open library.</summary>
    public bool IsOpen { get; }

    /// <summary>Gets the accessible name of the row's menu button.</summary>
    public string MoreActionsName { get; }

    /// <summary>Gets or sets a value indicating whether the library's folder can be reached.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanShowInFolder), nameof(CanDelete), nameof(ShowInFolderWhy), nameof(DeleteHelp), nameof(AccessibleName))]
    [NotifyCanExecuteChangedFor(nameof(ShowInFolderCommand), nameof(DeleteCommand))]
    public partial bool IsAvailable { get; set; }

    /// <summary>Gets or sets why it couldn't be opened, or <see langword="null"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem), nameof(Reason), nameof(CanTryAgain), nameof(CanFindFolder), nameof(CanRemoveInline), nameof(CanCheckForUpdates), nameof(AccessibleName))]
    public partial LibraryOpenError? Problem { get; set; }

    /// <summary>Gets or sets the name of the other library found in the chosen folder, or <see langword="null"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OtherLibraryText), nameof(HasOtherLibrary))]
    public partial string? OtherName { get; set; }

    /// <summary>Gets or sets the chosen folder that holds another library.</summary>
    public string? OtherDirectory { get; set; }

    /// <summary>Gets a value indicating whether the row says why it can't be opened.</summary>
    public bool HasProblem => Problem is not null;

    /// <summary>Gets the reason text.</summary>
    public string? Reason => Problem is { } problem ? localizer.Get("Switcher_Reason_" + problem) : null;

    /// <summary>Gets a value indicating whether "Try again" is offered.</summary>
    public bool CanTryAgain => Problem is LibraryOpenError.NotFound or LibraryOpenError.InUse or LibraryOpenError.NotWritable or LibraryOpenError.MigrationFailed;

    /// <summary>Gets a value indicating whether "Find folder…" is offered.</summary>
    public bool CanFindFolder => Problem is LibraryOpenError.NotFound or LibraryOpenError.NotALibrary;

    /// <summary>Gets a value indicating whether "Remove" is offered under the reason.</summary>
    public bool CanRemoveInline => CanFindFolder && !IsOpen;

    /// <summary>Gets a value indicating whether "Check for updates" is offered.</summary>
    public bool CanCheckForUpdates => Problem is LibraryOpenError.NewerVersion;

    /// <summary>Gets a value indicating whether the chosen folder held another library.</summary>
    public bool HasOtherLibrary => OtherName is not null;

    /// <summary>Gets the text about the other library.</summary>
    public string? OtherLibraryText => OtherName is { } name ? localizer.Format("Switcher_OtherLibrary", name) : null;

    /// <summary>Gets a value indicating whether "Open" is offered in the row menu.</summary>
    public bool CanOpen => !IsOpen;

    /// <summary>Gets a value indicating whether "Remove from list" is offered in the row menu.</summary>
    public bool CanRemove => !IsOpen;

    /// <summary>Gets a value indicating whether the folder can be shown.</summary>
    public bool CanShowInFolder => IsAvailable;

    /// <summary>Gets a value indicating whether the library can be deleted from disk.</summary>
    public bool CanDelete => IsAvailable;

    /// <summary>Gets why "Open" is disabled, or <see langword="null"/>.</summary>
    public string? OpenWhy => IsOpen ? localizer.Get("Switcher_IsOpen") : null;

    /// <summary>Gets why "Show in folder" is disabled, or <see langword="null"/>.</summary>
    public string? ShowInFolderWhy => IsAvailable ? null : localizer.Get("Switcher_NotFound");

    /// <summary>Gets the line under "Remove from list".</summary>
    public string RemoveHelp => localizer.Get(IsOpen ? "Switcher_IsOpen" : "Switcher_RemoveHelp");

    /// <summary>Gets the line under "Delete library from disk…".</summary>
    public string DeleteHelp => localizer.Get(IsAvailable ? "Switcher_DeleteHelp" : "Switcher_NotFound");

    /// <summary>Gets the row's accessible name.</summary>
    public string AccessibleName => HasProblem
        ? localizer.Format("Switcher_RowUnavailable", Name, Reason!)
        : localizer.Format(IsOpen ? "Switcher_RowOpenNow" : "Switcher_Row", Name, Path);

    /// <summary>
    /// Returns the name, which typing in the list jumps to.
    /// </summary>
    /// <returns>The name.</returns>
    public override string ToString() => Name;

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private Task OpenAsync() => switcher.OpenAsync(this);

    [RelayCommand(CanExecute = nameof(CanShowInFolder))]
    private Task ShowInFolderAsync() => switcher.ShowInFolderAsync(this);

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private Task RemoveAsync() => switcher.RemoveAsync(this);

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private Task DeleteAsync() => switcher.DeleteAsync(this);

    [RelayCommand]
    private Task TryAgainAsync() => switcher.TryAgainAsync(this);

    [RelayCommand]
    private Task FindFolderAsync() => switcher.FindFolderAsync(this);

    [RelayCommand]
    private Task CheckForUpdatesAsync() => switcher.CheckForUpdatesAsync();

    [RelayCommand]
    private Task OpenOtherAsync() => switcher.OpenOtherAsync(this);
}
