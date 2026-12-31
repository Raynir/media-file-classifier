using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Abstractions.Updates;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.UseCases.Updates;

namespace MediaFileClassifier.Ui.Updates;

/// <summary>
/// The pages of the update card.
/// </summary>
public enum UpdatePage
{
    /// <summary>A manual check is running (3.6).</summary>
    Checking,

    /// <summary>The manual check found nothing newer (3.6).</summary>
    UpToDate,

    /// <summary>The manual check failed (3.7).</summary>
    CheckFailed,

    /// <summary>A newer release, with its notes (3.1).</summary>
    Available,

    /// <summary>The download is under way (3.2).</summary>
    Downloading,

    /// <summary>The download failed or didn't pass the check (3.7).</summary>
    DownloadFailed,

    /// <summary>Downloaded and verified (3.3).</summary>
    Ready,

    /// <summary>Restart now while jobs run (3.4).</summary>
    Jobs,

    /// <summary>The notes of the running version after an update (5).</summary>
    WhatsNew,
}

/// <summary>
/// The update card (E19-S05, design sections 3 and 5) on the shared overlay card. It follows the update service, so
/// a download finishing while the card is open moves it to Ready, and closing it never stops the download (D838).
/// </summary>
public sealed partial class UpdateViewModel : ViewModelBase, IDisposable
{
    private readonly UpdateService service;
    private readonly UpdateRestart restart;
    private readonly ISettingsStore settings;
    private readonly Localizer localizer;
    private readonly ILinkLauncher? links;
    private readonly Action<Action> post;
    private CancellationTokenSource? check;

    /// <summary>
    /// Initializes a new instance of the <see cref="UpdateViewModel"/> class.
    /// </summary>
    /// <param name="service">The update service.</param>
    /// <param name="restart">Restarts into the update.</param>
    /// <param name="settings">The settings, for the channel.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="links">Opens the release page.</param>
    /// <param name="post">Runs an action on the UI thread; tests run it at once.</param>
    public UpdateViewModel(
        UpdateService service,
        UpdateRestart restart,
        ISettingsStore settings,
        Localizer localizer,
        ILinkLauncher? links = null,
        Action<Action>? post = null)
    {
        this.service = service;
        this.restart = restart;
        this.settings = settings;
        this.localizer = localizer;
        this.links = links;
        this.post = post ?? (action => UiDispatch.Post(action));
        service.Changed += (_, _) => this.post(Follow);
    }

    /// <summary>Gets or sets a value indicating whether the card is open.</summary>
    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    /// <summary>Gets the page shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(IsChecking), nameof(IsUpToDate), nameof(IsCheckFailed), nameof(IsAvailable))]
    [NotifyPropertyChangedFor(nameof(IsDownloading), nameof(IsDownloadFailed), nameof(IsReady), nameof(IsJobs), nameof(IsWhatsNew))]
    [NotifyPropertyChangedFor(nameof(ShowsNotes), nameof(ShowsDetails))]
    public partial UpdatePage Page { get; private set; }

    /// <summary>Gets a value indicating whether the Ready page shows the notes again (What's new).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsNotes))]
    public partial bool ReadyShowsNotes { get; private set; }

    /// <summary>Gets the line under "You're up to date", or the jobs' count text.</summary>
    [ObservableProperty]
    public partial string StatusText { get; private set; } = string.Empty;

    /// <summary>Gets the technical reason of a failure, for the tooltip.</summary>
    [ObservableProperty]
    public partial string? ErrorDetail { get; private set; }

    /// <summary>Gets the notes shown on the What's new page after an update.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Notes), nameof(HasNotes))]
    public partial string? CurrentNotes { get; private set; }

    /// <summary>Gets the version shown on the What's new page after an update.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial string CurrentVersionShown { get; private set; } = string.Empty;

    /// <summary>Gets the card's title, also its accessible name.</summary>
    public string Title => Page == UpdatePage.WhatsNew ? localizer.Format("Update_Title_WhatsNew", CurrentVersionShown) : localizer.Get(Page switch
    {
        UpdatePage.Checking or UpdatePage.UpToDate or UpdatePage.CheckFailed => "Update_Title_Check",
        UpdatePage.Downloading => "Update_Title_Downloading",
        UpdatePage.Ready => "Update_Title_Ready",
        UpdatePage.Jobs => "Update_Jobs_Title",
        _ => "Update_Title_Available",
    });

    /// <summary>Gets a value indicating whether a check runs.</summary>
    public bool IsChecking => Page == UpdatePage.Checking;

    /// <summary>Gets a value indicating whether the app is up to date.</summary>
    public bool IsUpToDate => Page == UpdatePage.UpToDate;

    /// <summary>Gets a value indicating whether the manual check failed.</summary>
    public bool IsCheckFailed => Page == UpdatePage.CheckFailed;

    /// <summary>Gets a value indicating whether the Available page shows.</summary>
    public bool IsAvailable => Page == UpdatePage.Available;

    /// <summary>Gets a value indicating whether the download runs.</summary>
    public bool IsDownloading => Page == UpdatePage.Downloading;

    /// <summary>Gets a value indicating whether the download failed.</summary>
    public bool IsDownloadFailed => Page == UpdatePage.DownloadFailed;

    /// <summary>Gets a value indicating whether the update is ready.</summary>
    public bool IsReady => Page == UpdatePage.Ready;

    /// <summary>Gets a value indicating whether the jobs choice shows.</summary>
    public bool IsJobs => Page == UpdatePage.Jobs;

    /// <summary>Gets a value indicating whether the What's new page after an update shows.</summary>
    public bool IsWhatsNew => Page == UpdatePage.WhatsNew;

    /// <summary>Gets a value indicating whether the version and notes block shows.</summary>
    public bool ShowsDetails => Page is UpdatePage.Available or UpdatePage.DownloadFailed;

    /// <summary>Gets a value indicating whether the notes box shows.</summary>
    public bool ShowsNotes => Page is UpdatePage.Available or UpdatePage.WhatsNew || (Page == UpdatePage.Ready && ReadyShowsNotes);

    /// <summary>Gets the update, or <see langword="null"/>.</summary>
    public AvailableUpdate? Update => service.Update;

    /// <summary>Gets the version, date and size line.</summary>
    public string MetaText => Update is not { } update
        ? string.Empty
        : update.ReleasedAt is { } released
            ? localizer.Format("Update_Meta", update.Version, Format.Date(released.ToLocalTime()), Format.FileSize(update.Size))
            : localizer.Format("Update_MetaNoDate", update.Version, Format.FileSize(update.Size));

    /// <summary>Gets the running version and channel line.</summary>
    public string CurrentText => localizer.Format("Update_Current", service.CurrentVersion, ChannelName);

    /// <summary>Gets a value indicating whether the update is a Beta release.</summary>
    public bool IsBeta => Update?.IsPrerelease == true;

    /// <summary>Gets the notes to show: the update's, or the running version's on the What's new page.</summary>
    public string? Notes => Page == UpdatePage.WhatsNew ? CurrentNotes : Update?.NotesMarkdown;

    /// <summary>Gets a value indicating whether there are notes to show.</summary>
    public bool HasNotes => !string.IsNullOrWhiteSpace(Notes);

    /// <summary>Gets a value indicating whether the update is the skipped version.</summary>
    public bool IsSkipped => service.IsSkipped;

    /// <summary>Gets the download's percentage.</summary>
    public int Percent => service.DownloadPercent;

    /// <summary>Gets the "26 MB of 58 MB" line.</summary>
    public string ProgressText => Update is not { } update
        ? string.Empty
        : localizer.Format("Update_Progress", Format.FileSize(update.Size * service.DownloadPercent / 100), Format.FileSize(update.Size));

    /// <summary>Gets the progress bar's accessible name.</summary>
    public string ProgressName => localizer.Format("Update_ProgressName", service.DownloadPercent);

    /// <summary>Gets the Downloading page's heading.</summary>
    public string DownloadingTitle => localizer.Format("Update_DownloadingTitle", Update?.Version ?? string.Empty);

    /// <summary>Gets the Ready page's text.</summary>
    public string ReadyText => localizer.Format("Update_ReadyBody", Update?.Version ?? string.Empty);

    /// <summary>Gets a value indicating whether the download failed the verification.</summary>
    public bool IsVerifyFailure => service.DownloadFailure == UpdateDownloadFailure.Verification;

    /// <summary>Gets the download failure's text.</summary>
    public string DownloadErrorText => localizer.Get(IsVerifyFailure ? "Update_Error_Verify" : "Update_Error_Download");

    /// <summary>Gets the download failure's reason line, or empty.</summary>
    public string DownloadErrorReason => service.DownloadFailure switch
    {
        UpdateDownloadFailure.Network => localizer.Get("Update_Error_Network"),
        UpdateDownloadFailure.DiskFull => localizer.Get("Update_Error_DiskFull"),
        _ => string.Empty,
    };

    private string ChannelName => localizer.Get(settings.Get(UpdateSettings.Channel) == UpdateChannel.Beta ? "Update_Channel_Beta" : "Update_Channel_Stable");

    /// <summary>
    /// Opens the card at the update's state, from the toast, the status bar or the Help menu. With nothing known yet
    /// it checks first.
    /// </summary>
    /// <returns>A task that completes when the card shows its page.</returns>
    public Task ShowAsync()
    {
        if (service.State == UpdateState.None)
        {
            return CheckAsync();
        }

        Page = PageOfService();
        ReadyShowsNotes = false;
        IsOpen = true;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Help › Check for updates and Settings › Check now: checks and shows the result (3.6, 3.7), a skipped release
    /// included (D841).
    /// </summary>
    /// <returns>A task that completes when the check is done.</returns>
    [RelayCommand]
    public async Task CheckAsync()
    {
        if (service.State is UpdateState.Downloading or UpdateState.Ready)
        {
            Page = PageOfService();
            IsOpen = true;
            return;
        }

        check?.Cancel();
        var cancellation = check = new CancellationTokenSource();
        Page = UpdatePage.Checking;
        IsOpen = true;
        try
        {
            var found = await service.CheckNowAsync(cancellation.Token).ConfigureAwait(true);
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            if (found is null)
            {
                StatusText = localizer.Format("Update_Version_Checked", service.CurrentVersion, ChannelName, localizer.Get("Update_CheckedJustNow"));
                Page = UpdatePage.UpToDate;
            }
            else
            {
                Page = PageOfService();
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Cancelled: the card closed already.
        }
        catch (Exception ex) when (ex is UpdateCheckException or IOException or UnauthorizedAccessException)
        {
            ErrorDetail = ex.Message;
            Page = UpdatePage.CheckFailed;
        }
    }

    /// <summary>
    /// Shows the running version's notes after an update (5.1).
    /// </summary>
    /// <param name="version">The version updated to.</param>
    public void ShowWhatsNew(string version)
    {
        CurrentVersionShown = version;
        CurrentNotes = service.CurrentReleaseNotes();
        Page = UpdatePage.WhatsNew;
        IsOpen = true;
    }

    /// <inheritdoc />
    public void Dispose() => check?.Dispose();

    /// <summary>
    /// Asks how to restart while jobs run (3.4).
    /// </summary>
    /// <param name="running">How many jobs run.</param>
    public void ShowJobs(int running)
    {
        StatusText = running == 1 ? localizer.Get("Update_Jobs_BodyOne") : localizer.Format("Update_Jobs_Body", Format.Number(running));
        Page = UpdatePage.Jobs;
        IsOpen = true;
    }

    [RelayCommand]
    private void Download()
    {
        service.StartDownload();
        Page = PageOfService();
    }

    [RelayCommand]
    private void Skip()
    {
        service.Skip();
        Close();
    }

    [RelayCommand]
    private void StopSkipping() => service.StopSkipping();

    /// <summary>
    /// Closes the card; a download goes on (D838), a check is cancelled.
    /// </summary>
    [RelayCommand]
    private void Close()
    {
        check?.Cancel();
        IsOpen = false;
    }

    [RelayCommand]
    private void Cancel()
    {
        if (Page == UpdatePage.Downloading)
        {
            service.CancelDownload();
        }
        else if (Page == UpdatePage.Jobs)
        {
            Page = PageOfService();
        }
        else
        {
            Close();
        }
    }

    [RelayCommand]
    private Task RetryAsync()
    {
        if (Page == UpdatePage.DownloadFailed)
        {
            Download();
            return Task.CompletedTask;
        }

        return CheckAsync();
    }

    [RelayCommand]
    private void ToggleNotes() => ReadyShowsNotes = !ReadyShowsNotes;

    [RelayCommand]
    private async Task OpenReleasePageAsync()
    {
        if (links is not null && Update is { } update)
        {
            await links.OpenAsync(update.ReleasePage).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task RestartNowAsync()
    {
        var running = await restart.TryRestartNowAsync().ConfigureAwait(true);
        if (running > 0)
        {
            ShowJobs(running);
        }
        else if (!service.IsRestartRequested && service.IsAnotherCopyRunning())
        {
            // The message that says so would be dimmed behind the card.
            IsOpen = false;
        }
    }

    [RelayCommand]
    private void WaitForJobs()
    {
        restart.WaitForJobs();
        IsOpen = false;
    }

    [RelayCommand]
    private Task PauseAndRestartAsync()
    {
        IsOpen = false;
        return restart.RestartAsync();
    }

    private UpdatePage PageOfService() => service.State switch
    {
        UpdateState.Downloading => UpdatePage.Downloading,
        UpdateState.Ready => UpdatePage.Ready,
        UpdateState.Available when service.DownloadFailure is not null => UpdatePage.DownloadFailed,
        UpdateState.Available => UpdatePage.Available,
        _ => UpdatePage.UpToDate,
    };

    private void Follow()
    {
        // The pages that show the service's state follow it; a check, the jobs choice and What's new stay.
        if (IsOpen && Page is UpdatePage.Available or UpdatePage.Downloading or UpdatePage.DownloadFailed or UpdatePage.Ready)
        {
            Page = PageOfService();
        }

        OnPropertyChanged(nameof(Update));
        OnPropertyChanged(nameof(MetaText));
        OnPropertyChanged(nameof(CurrentText));
        OnPropertyChanged(nameof(IsBeta));
        OnPropertyChanged(nameof(Notes));
        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(IsSkipped));
        OnPropertyChanged(nameof(Percent));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(ProgressName));
        OnPropertyChanged(nameof(DownloadingTitle));
        OnPropertyChanged(nameof(ReadyText));
        OnPropertyChanged(nameof(IsVerifyFailure));
        OnPropertyChanged(nameof(DownloadErrorText));
        OnPropertyChanged(nameof(DownloadErrorReason));
    }
}
