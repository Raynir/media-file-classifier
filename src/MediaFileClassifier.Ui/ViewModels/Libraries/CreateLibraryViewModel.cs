using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Libraries.AddLibraryFolders;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediatR;

namespace MediaFileClassifier.Ui.ViewModels.Libraries;

/// <summary>
/// The create-library dialog (E02-S01-T03): first a name and a location, checked as the user types; then, once the
/// library is created and open, the folders to index.
/// </summary>
public sealed partial class CreateLibraryViewModel : ViewModelBase
{
    private readonly LibrarySwitchNotices? notices;
    private readonly ISender sender;
    private readonly IPlatformServices platform;
    private readonly Localizer localizer;

    /// <summary>
    /// Initializes a new instance of the <see cref="CreateLibraryViewModel"/> class.
    /// </summary>
    /// <param name="sender">Sends the library commands.</param>
    /// <param name="platform">Folder pickers.</param>
    /// <param name="locations">The default location.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="notices">Says what continues in the library that was left, or <see langword="null"/>.</param>
    public CreateLibraryViewModel(ISender sender, IPlatformServices platform, ILibraryLocations locations, Localizer localizer, LibrarySwitchNotices? notices = null)
    {
        this.notices = notices;
        this.sender = sender;
        this.platform = platform;
        this.localizer = localizer;
        Fields = new LibraryLocationFieldsViewModel(sender, platform, locations, localizer);
        Fields.ValidityChanged += (_, _) => CreateCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Raised when the dialog should close: after Done, or on Cancel before the library is created.
    /// </summary>
    public event EventHandler? CloseRequested;

    /// <summary>
    /// Gets the name and location, shared with the setup wizard's library step.
    /// </summary>
    public LibraryLocationFieldsViewModel Fields { get; }

    /// <summary>
    /// Gets a value indicating whether the library is being created: the dialog shows progress, its inputs and Cancel are
    /// off, and it can't be closed until the library is there or the attempt failed (MFC-1161).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    [NotifyCanExecuteChangedFor(nameof(CloseCommand))]
    public partial bool IsCreating { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the name and location can be edited.
    /// </summary>
    public bool IsEditable => !IsCreating;

    /// <summary>
    /// Gets a value indicating whether the library has been created, so the dialog shows the folders step.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDetailsStep))]
    public partial bool IsFoldersStep { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the dialog shows the name and location step.
    /// </summary>
    public bool IsDetailsStep => !IsFoldersStep;

    /// <summary>
    /// Gets why the last picked folder wasn't added, or <c>null</c>.
    /// </summary>
    [ObservableProperty]
    public partial string? FolderMessage { get; private set; }

    /// <summary>
    /// Gets the folders added to the new library.
    /// </summary>
    public ObservableCollection<string> Folders { get; } = [];

    /// <summary>
    /// Checks the name and location again. The dialog calls it when it opens; edits call it too.
    /// </summary>
    /// <returns>A task that completes when the check is done.</returns>
    public Task ValidateAsync() => Fields.ValidateAsync();

    partial void OnIsCreatingChanged(bool value) => Fields.IsEditable = !value;

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task CreateAsync()
    {
        IsCreating = true;
        CreateLibraryResult result;
        try
        {
            result = await sender.Send(new CreateLibraryCommand(Fields.Name, Fields.Location));
        }
        finally
        {
            IsCreating = false;
        }

        if (result.Succeeded)
        {
            notices?.Opened(result.Left, import: null);
            IsFoldersStep = true;
            Fields.Error = null;
        }
        else
        {
            Fields.IsValid = false;
            Fields.Error = result.LocationError is { } locationError
                ? Fields.Message(locationError)
                : localizer.Get("LibraryOpenError_" + result.OpenError);
        }
    }

    private bool CanCreate() => Fields.IsValid && !IsCreating;

    [RelayCommand]
    private async Task AddFolderAsync()
    {
        if (await platform.PickFolderAsync(localizer.Get("CreateLibrary_PickFolder")) is { } folder)
        {
            // Overlaps are handled as in the folders dialog, without asking: the library is new and empty (E02-S03-T02).
            var result = await sender.Send(new AddLibraryFoldersCommand([folder]));
            foreach (var merged in result.Merged)
            {
                Folders.Remove(merged.DisplayPath);
            }

            foreach (var added in result.Added)
            {
                Folders.Add(added.DisplayPath);
            }

            FolderMessage = result.Refused.Count == 0 ? null : localizer.Format("Folders_InsideIndexed", folder.Id, result.Refused[0].CoveredBy.DisplayPath);
        }
    }

    [RelayCommand(CanExecute = nameof(IsEditable))]
    private void Close()
    {
        if (!IsCreating)
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
    }
}
