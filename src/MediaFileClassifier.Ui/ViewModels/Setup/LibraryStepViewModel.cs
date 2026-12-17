using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Libraries;
using MediaFileClassifier.UseCases.Libraries.AddLibraryFolders;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Setup;

/// <summary>
/// The library step (D848, first run only): the create-library dialog's name and location fields with the same rules
/// and messages, and the folders to add. Its Next button, "Create library and start", creates the library, which opens
/// it, and adds the folders, which starts the import. A library needs no folder; the button then says "Create library".
/// </summary>
public sealed partial class LibraryStepViewModel : WizardStepViewModel
{
    private readonly ISender sender;
    private readonly IPlatformServices platform;
    private readonly ILogger logger;
    private string? created;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryStepViewModel"/> class.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="sender">Validates, creates the library and adds the folders.</param>
    /// <param name="platform">The folder pickers.</param>
    /// <param name="locations">The default location.</param>
    /// <param name="logger">Logger.</param>
    public LibraryStepViewModel(Localizer localizer, ISender sender, IPlatformServices platform, ILibraryLocations locations, ILogger? logger = null)
        : base(WizardStepId.Library, localizer)
    {
        this.sender = sender;
        this.platform = platform;
        this.logger = logger ?? NullLogger.Instance;
        Fields = new LibraryLocationFieldsViewModel(sender, platform, locations, localizer);
        Fields.ValidityChanged += (_, _) => UpdateNext();
        Folders.CollectionChanged += OnFoldersChanged;
        UpdateNext();
    }

    /// <inheritdoc />
    public override string Title => Localizer.Get("Wizard_Library_Title");

    /// <inheritdoc />
    public override string Intro => Localizer.Get("Wizard_Library_Intro");

    /// <inheritdoc />
    public override string? Result => created is null
        ? null
        : Localizer.Format(Folders.Count > 0 ? "Wizard_Done_Library" : "Wizard_Done_LibraryEmpty", created);

    /// <summary>
    /// Gets the name and location, shared with the create-library dialog.
    /// </summary>
    public LibraryLocationFieldsViewModel Fields { get; }

    /// <summary>
    /// Gets the folders to add.
    /// </summary>
    public ObservableCollection<FolderHandle> Folders { get; } = [];

    /// <summary>
    /// Gets a value indicating whether the library is being created.
    /// </summary>
    [ObservableProperty]
    public partial bool IsCreating { get; private set; }

    /// <summary>
    /// Gets why the last folders couldn't all be added, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? FolderMessage { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the library was created, so the fields and folders are fixed.
    /// </summary>
    public bool IsCreated => created is not null;

    /// <inheritdoc />
    public override async Task<bool> ApplyAsync()
    {
        if (created is not null)
        {
            return true;
        }

        IsCreating = true;
        Fields.IsEditable = false;
        try
        {
            var result = await sender.Send(new CreateLibraryCommand(Fields.Name, Fields.Location));
            if (!result.Succeeded)
            {
                Fields.IsValid = false;
                Fields.Error = result.LocationError is { } locationError
                    ? Fields.Message(locationError)
                    : Localizer.Get("LibraryOpenError_" + result.OpenError);
                return false;
            }

            created = Fields.Name.Trim();
            OnPropertyChanged(nameof(IsCreated));
            AddFolderCommand.NotifyCanExecuteChanged();
            RemoveFolderCommand.NotifyCanExecuteChanged();
            if (Folders.Count > 0)
            {
                await AddFoldersAsync();
            }

            return true;
        }
        finally
        {
            IsCreating = false;
            Fields.IsEditable = created is null;
        }
    }

    private async Task AddFoldersAsync()
    {
        try
        {
            // Overlaps are handled as in the create-library dialog, without asking: the library is new and empty.
            var result = await sender.Send(new AddLibraryFoldersCommand([.. Folders]));
            FolderMessage = result.Refused.Count == 0
                ? null
                : Localizer.Format("Folders_InsideIndexed", result.Refused[0].Folder.Id, result.Refused[0].CoveredBy.DisplayPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // The library is there; its folders can still be added from the folders window.
            LogAddFoldersFailed(ex);
        }
    }

    private bool CanEditFolders() => created is null;

    [RelayCommand(CanExecute = nameof(CanEditFolders))]
    private async Task AddFolderAsync()
    {
        if (await platform.PickFolderAsync(Localizer.Get("CreateLibrary_PickFolder")) is { } folder
            && !Folders.Any(existing => string.Equals(existing.Id, folder.Id, StringComparison.OrdinalIgnoreCase)))
        {
            Folders.Add(folder);
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditFolders))]
    private void RemoveFolder(FolderHandle? folder)
    {
        if (folder is not null)
        {
            Folders.Remove(folder);
        }
    }

    private void OnFoldersChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateNext();

    private void UpdateNext()
    {
        CanGoNext = Fields.IsValid || created is not null;
        NextLabel = Localizer.Get(Folders.Count > 0 ? "Wizard_Library_CreateStart" : "Wizard_Library_Create");
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The setup wizard couldn't add the folders to the new library")]
    private partial void LogAddFoldersFailed(Exception exception);
}
