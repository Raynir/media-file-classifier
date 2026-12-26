using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.Settings;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.UseCases.Libraries.RecentLibraryList;
using MediatR;

namespace MediaFileClassifier.Ui.ViewModels.Settings;

/// <summary>
/// The "App data" section, last in Settings &gt; General (MFC-865, D832): where the app keeps its settings, logs,
/// caches and models and how much space they take, "Open folder" and "Remove app data…". Removing asks first, then
/// schedules the folder to be deleted once the app has exited and closes the app. Libraries are never removed: when
/// one is inside the folder, nothing is removed and the section says why.
/// </summary>
public sealed partial class AppDataSectionViewModel : ViewModelBase
{
    private readonly IAppDataUsage usage;
    private readonly IFolderLauncher folderLauncher;
    private readonly ISender sender;
    private readonly ILibrarySession session;
    private readonly IRemoveAppDataDialog dialog;
    private readonly IAppExit exit;
    private readonly Localizer localizer;
    private readonly IAppDataRemover? remover;
    private readonly ICapabilityService? capabilities;

    /// <summary>
    /// Initializes a new instance of the <see cref="AppDataSectionViewModel"/> class. The folder's size is measured
    /// in the background from here on.
    /// </summary>
    /// <param name="paths">Per-user app folders, with the data folder.</param>
    /// <param name="usage">Measures the data folder.</param>
    /// <param name="folderLauncher">Opens the folder in the file manager.</param>
    /// <param name="sender">Reads the recent libraries.</param>
    /// <param name="session">The open library.</param>
    /// <param name="dialog">Asks before removing.</param>
    /// <param name="exit">Closes the app after the removal is scheduled.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="remover">Removes the data folder after the app exits, or <see langword="null"/> where the platform can't.</param>
    /// <param name="capabilities">Tells whether FFmpeg and the Windows extensions were found, so the section can link to where to get them (MFC-1170, E03-S08), or <see langword="null"/> for no link.</param>
    public AppDataSectionViewModel(
        IAppPaths paths,
        IAppDataUsage usage,
        IFolderLauncher folderLauncher,
        ISender sender,
        ILibrarySession session,
        IRemoveAppDataDialog dialog,
        IAppExit exit,
        Localizer localizer,
        IAppDataRemover? remover = null,
        ICapabilityService? capabilities = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        this.usage = usage;
        this.folderLauncher = folderLauncher;
        this.sender = sender;
        this.session = session;
        this.dialog = dialog;
        this.exit = exit;
        this.localizer = localizer;
        this.remover = remover;
        this.capabilities = capabilities;
        Folder = paths.DataDirectory;
        FfmpegNote = localizer.Format("AppData_FfmpegNote", paths.FfmpegDirectory);
        Size = localizer.Get("AppData_SizeUnknown");
        UpdateMissingDecoders();
        Measuring = MeasureAsync();
    }

    /// <summary>
    /// Gets the data folder.
    /// </summary>
    public string Folder { get; }

    /// <summary>
    /// Gets the note that an <c>ffmpeg</c> folder in the data folder is the user's and is kept (MFC-1166).
    /// </summary>
    public string FfmpegNote { get; }

    /// <summary>
    /// Gets a value indicating whether FFmpeg wasn't found, so the section links to where it can be downloaded (MFC-1170).
    /// </summary>
    [ObservableProperty]
    public partial bool IsFfmpegMissing { get; private set; }

    /// <summary>
    /// Gets a value indicating whether Windows lacks the extensions for HEIC pictures, so the section links to them.
    /// </summary>
    [ObservableProperty]
    public partial bool IsHeicExtensionMissing { get; private set; }

    /// <summary>
    /// Gets a value indicating whether Windows lacks the extensions for AVIF pictures, so the section links to them.
    /// </summary>
    [ObservableProperty]
    public partial bool IsAvifExtensionMissing { get; private set; }

    /// <summary>
    /// Gets the data folder's size, formatted, or a placeholder until it's measured.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Description))]
    public partial string Size { get; private set; }

    /// <summary>
    /// Gets the description: where the settings, logs, caches and models are stored, and their size.
    /// </summary>
    public string Description => localizer.Format("AppData_Description", Folder, Size);

    /// <summary>
    /// Gets a value indicating whether this platform can remove the app data.
    /// </summary>
    public bool CanRemove => remover is not null;

    /// <summary>
    /// Gets why the app data wasn't removed, or an empty text.
    /// </summary>
    [ObservableProperty]
    public partial string Status { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the task of the last size measurement, for tests.
    /// </summary>
    internal Task Measuring { get; private set; }

    /// <summary>
    /// Measures the folder again and clears an earlier refusal, when the section is shown again.
    /// </summary>
    public void Refresh()
    {
        Status = string.Empty;
        UpdateMissingDecoders();
        if (Measuring.IsCompleted)
        {
            Measuring = MeasureAsync();
        }
    }

    private void UpdateMissingDecoders()
    {
        IsFfmpegMissing = capabilities?.Get(KnownCapabilities.VideoAnalysis).IsAvailable == false;
        IsHeicExtensionMissing = capabilities?.Get(KnownCapabilities.HeicImages).Reason?.Code == CapabilityReasons.HeicExtensionsNotFound;
        IsAvifExtensionMissing = capabilities?.Get(KnownCapabilities.AvifImages).Reason?.Code == CapabilityReasons.AvifExtensionsNotFound;
    }

    [RelayCommand]
    private Task OpenFolderAsync() => folderLauncher.OpenFolderAsync(Folder);

    [RelayCommand]
    private async Task RemoveAsync()
    {
        if (remover is null)
        {
            return;
        }

        Status = string.Empty;
        var libraries = await KnownLibrariesAsync().ConfigureAwait(true);
        // The checks walk the whole folder, so they run off the UI thread.
        if (Refused(await Task.Run(() => remover.Check(libraries)).ConfigureAwait(true)))
        {
            return;
        }

        // The size in the question is fresh: the folder may have grown since the page opened.
        Measuring = MeasureAsync();
        await Measuring.ConfigureAwait(true);
        if (!await dialog.AskAsync(new RemoveAppDataConfirmationViewModel(Size, localizer)).ConfigureAwait(true)
            || !await exit.ConfirmLeaveAsync().ConfigureAwait(true))
        {
            return;
        }

        // When the exit is cancelled after all (staged changes kept, a window that won't close), nothing is removed later.
        if (!Refused(await Task.Run(() => remover.ScheduleRemovalOnExit(libraries)).ConfigureAwait(true))
            && !await exit.ExitAsync().ConfigureAwait(true))
        {
            remover.CancelScheduledRemoval();
        }
    }

    private bool Refused(AppDataRemovalCheck check)
    {
        Status = check.Status switch
        {
            AppDataRemovalStatus.Allowed => string.Empty,
            AppDataRemovalStatus.LibraryInside => localizer.Format("AppData_LibraryInside", check.Library),
            _ => localizer.Get("AppData_UnsafeFolder"),
        };
        return check.Status != AppDataRemovalStatus.Allowed;
    }

    private async Task<IReadOnlyCollection<string>> KnownLibrariesAsync()
    {
        var recent = await sender.Send(new GetRecentLibrariesQuery()).ConfigureAwait(true);
        List<string> folders = [.. recent.Select(item => item.Library.Path)];
        if (session.Current is { } open)
        {
            folders.Add(open.Layout.RootDirectory);
        }

        return folders;
    }

    private async Task MeasureAsync()
    {
        try
        {
            Size = Format.FileSize(await usage.MeasureAsync().ConfigureAwait(true));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The size stays unknown; the folder can still be opened and removed.
        }
    }
}
