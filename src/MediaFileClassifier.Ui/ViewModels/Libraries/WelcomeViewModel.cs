using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Setup;
using MediaFileClassifier.Ui.ViewModels.Setup;
using MediaFileClassifier.UseCases.Libraries.RecentLibraryList;
using MediatR;

namespace MediaFileClassifier.Ui.ViewModels.Libraries;

/// <summary>
/// The welcome screen (E02-S01-T02, E02-S02-T02), shown in the browser area while no library is open: create,
/// open, the recent libraries, and why the last library didn't reopen.
/// </summary>
public sealed partial class WelcomeViewModel : ViewModelBase
{
    private readonly LibraryDialogs dialogs;
    private readonly LibraryOpener opener;
    private readonly ISender sender;
    private readonly Localizer localizer;
    private readonly SetupWizardHost? setup;
    private readonly IBackupDialogs? backups;

    /// <summary>
    /// Initializes a new instance of the <see cref="WelcomeViewModel"/> class.
    /// </summary>
    /// <param name="dialogs">Opens the library dialogs.</param>
    /// <param name="opener">Opens libraries.</param>
    /// <param name="sender">Sends the recent-list requests.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="setup">Shows the setup wizard, for the "Finish setting up" banner (E19-S07), or <see langword="null"/>.</param>
    /// <param name="notices">Tells when the recent libraries changed, or <see langword="null"/>.</param>
    /// <param name="backups">Restores a backup as a new library.</param>
    public WelcomeViewModel(LibraryDialogs dialogs, LibraryOpener opener, ISender sender, Localizer localizer, SetupWizardHost? setup = null, LibrarySwitchNotices? notices = null, IBackupDialogs? backups = null)
    {
        this.setup = setup;
        this.backups = backups;
        this.dialogs = dialogs;
        this.opener = opener;
        this.sender = sender;
        this.localizer = localizer;
        IsOpening = opener.IsOpening;
        if (notices is not null)
        {
            // A library removed or put back from a toast or the delete dialog.
            notices.ListChanged += async (_, _) => await RefreshAsync();
        }

        opener.IsOpeningChanged += (_, _) =>
        {
            IsOpening = opener.IsOpening;
            if (IsOpening)
            {
                Message = null;
            }
        };
    }

    /// <summary>
    /// Gets a value indicating whether a library is being opened, so the screen shows that instead of its actions (MFC-1162).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsOpening { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the actions and the recent list show.
    /// </summary>
    public bool IsIdle => !IsOpening;

    /// <summary>
    /// Gets the recent libraries, most recent first.
    /// </summary>
    public ObservableCollection<RecentLibraryViewModel> Recent { get; } = [];

    /// <summary>
    /// Gets or sets why a library couldn't be opened, or <c>null</c>.
    /// </summary>
    [ObservableProperty]
    public partial string? Message { get; set; }

    /// <summary>
    /// Gets a value indicating whether the "Finish setting up" banner shows: the first-run wizard was left midway
    /// (D844).
    /// </summary>
    [ObservableProperty]
    public partial bool ShowFinishSetup { get; private set; }

    /// <summary>
    /// Reloads the recent list, rechecking which libraries are reachable.
    /// </summary>
    /// <returns>A task that completes when the list is loaded.</returns>
    public async Task RefreshAsync()
    {
        var items = await sender.Send(new ListRecentLibrariesQuery());
        Recent.Clear();
        foreach (var item in items)
        {
            Recent.Add(new RecentLibraryViewModel(item, localizer, OpenRecentAsync, RemoveRecentAsync, LibraryDialogs.IsSupported ? DeleteRecentAsync : null));
        }

        ShowFinishSetup = setup is { HasUnfinishedRun: true, Current: null };
        Checking = Task.WhenAll(Recent.Select(CheckAsync));
    }

    /// <summary>
    /// Gets the availability checks of the rows: each row changes when its own drive has answered.
    /// </summary>
    internal Task Checking { get; private set; } = Task.CompletedTask;

    // The new library opens itself, and the shell leaves this screen with it.
    [RelayCommand]
    private Task RestoreBackupAsync() => backups?.ShowRestoreAsNewAsync(null) ?? Task.CompletedTask;

    [RelayCommand]
    private void ContinueSetup()
    {
        ShowFinishSetup = false;
        setup?.Open(SetupWizardMode.FirstRun);
    }

    [RelayCommand]
    private void DismissSetup()
    {
        ShowFinishSetup = false;
        setup?.Dismiss();
    }

    [RelayCommand]
    private Task CreateLibraryAsync() => dialogs.ShowCreateLibraryAsync();

    [RelayCommand]
    private Task OpenLibraryAsync() => opener.PickAndOpenAsync();

    private Task OpenRecentAsync(RecentLibraryViewModel library) => opener.OpenAsync(library.Path);

    private async Task CheckAsync(RecentLibraryViewModel library) =>
        library.IsAvailable = await sender.Send(new CheckRecentLibraryCommand(library.Path));

    private async Task DeleteRecentAsync(RecentLibraryViewModel library)
    {
        if (await dialogs.ShowDeleteLibraryAsync(library.Path, library.Name, isOpen: false))
        {
            await RefreshAsync();
        }
    }

    private async Task RemoveRecentAsync(RecentLibraryViewModel library)
    {
        await sender.Send(new RemoveRecentLibraryCommand(library.Path));
        Recent.Remove(library);
    }
}
