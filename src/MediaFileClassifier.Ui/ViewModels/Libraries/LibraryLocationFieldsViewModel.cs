using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Libraries;
using MediaFileClassifier.UseCases.Libraries.ValidateLibraryLocation;
using MediatR;

namespace MediaFileClassifier.Ui.ViewModels.Libraries;

/// <summary>
/// A new library's name and location, with their validation (E02-S01): shared by the create-library dialog and the
/// setup wizard's library step (D848), so both have the same fields, rules and messages.
/// </summary>
public sealed partial class LibraryLocationFieldsViewModel : ViewModelBase
{
    private readonly ISender sender;
    private readonly IPlatformServices platform;
    private readonly Localizer localizer;
    private bool nameEdited;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryLocationFieldsViewModel"/> class.
    /// </summary>
    /// <param name="sender">Sends the validation query.</param>
    /// <param name="platform">Shows the folder picker.</param>
    /// <param name="locations">Gives the default location.</param>
    /// <param name="localizer">UI strings.</param>
    public LibraryLocationFieldsViewModel(ISender sender, IPlatformServices platform, ILibraryLocations locations, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(locations);
        this.sender = sender;
        this.platform = platform;
        this.localizer = localizer;
        Location = locations.DefaultParentDirectory;
    }

    /// <summary>
    /// Raised when <see cref="IsValid"/> changes, so the owner's create button can update.
    /// </summary>
    public event EventHandler? ValidityChanged;

    /// <summary>
    /// Gets or sets the library's name.
    /// </summary>
    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the folder the library goes in.
    /// </summary>
    [ObservableProperty]
    public partial string Location { get; set; }

    /// <summary>
    /// Gets or sets what's wrong with the name or location, or with creating the library, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? Error { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the name and location are valid.
    /// </summary>
    [ObservableProperty]
    public partial bool IsValid { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the fields can be edited: not while the library is created.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BrowseCommand))]
    public partial bool IsEditable { get; set; } = true;

    /// <summary>
    /// Gets or sets the room the location needs, when that's more than a new library's: a backup to unpack.
    /// </summary>
    public long RequiredBytes { get; set; }

    /// <summary>
    /// Checks the name and location, and shows what's wrong.
    /// </summary>
    /// <returns>A task that completes when checked.</returns>
    public async Task ValidateAsync()
    {
        var error = await sender.Send(new ValidateLibraryLocationQuery(Name, Location) { RequiredBytes = RequiredBytes });
        IsValid = error is null;

        // Don't greet the user with "enter a name" before they've typed one.
        Error = error is null || (error == LibraryLocationError.NameMissing && !nameEdited) ? null : Message(error.Value);
    }

    /// <summary>
    /// Gets the message for a location error.
    /// </summary>
    /// <param name="error">The error.</param>
    /// <returns>The message.</returns>
    public string Message(LibraryLocationError error) => error == LibraryLocationError.NotEnoughSpace
        ? localizer.Format("LibraryLocationError_NotEnoughSpace", Format.FileSize(Math.Max(RequiredBytes, LibraryLocationRules.MinimumFreeBytes)))
        : localizer.Get("LibraryLocationError_" + error);

    partial void OnNameChanged(string value)
    {
        nameEdited = true;
        _ = ValidateAsync();
    }

    partial void OnLocationChanged(string value) => _ = ValidateAsync();

    partial void OnIsValidChanged(bool value) => ValidityChanged?.Invoke(this, EventArgs.Empty);

    [RelayCommand(CanExecute = nameof(IsEditable))]
    private async Task BrowseAsync()
    {
        if (await platform.PickFolderAsync(localizer.Get("CreateLibrary_PickLocation")) is { } folder)
        {
            Location = folder.Id;
        }
    }
}
