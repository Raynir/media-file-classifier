using System.Globalization;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Abstractions.Updates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.UseCases.Updates;

/// <summary>
/// Where an update stands (E19-S05).
/// </summary>
public enum UpdateState
{
    /// <summary>Nothing newer is known.</summary>
    None,

    /// <summary>A newer release was found and isn't downloaded.</summary>
    Available,

    /// <summary>The release is downloading.</summary>
    Downloading,

    /// <summary>The release is downloaded and verified, and is applied at the restart.</summary>
    Ready,
}

/// <summary>
/// Checks for updates and downloads them (E19-S05-T01, D837, D838, D841). Once started, it checks at once and then
/// whenever a day has passed since the last successful check (looked at every hour, so a computer that slept still
/// checks soon after it wakes), while "Check for updates automatically" is on. A new release on the user's channel is
/// announced once; a skipped one isn't. A failed background check is only logged. Nothing is ever applied here: see
/// <see cref="IAppUpdater.ApplyAfterExit"/>. <see cref="Changed"/> and <see cref="Announced"/> are raised on background
/// threads.
/// </summary>
public sealed partial class UpdateService : IDisposable
{
    /// <summary>
    /// How long after a successful check the next automatic one is due.
    /// </summary>
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

    /// <summary>
    /// How often the time since the last check is looked at.
    /// </summary>
    public static readonly TimeSpan Tick = TimeSpan.FromHours(1);

    private readonly object gate = new();
    private readonly SemaphoreSlim checking = new(1, 1);
    private readonly IAppUpdater updater;
    private readonly ISettingsStore settings;
    private readonly TimeProvider clock;
    private readonly IRunningAppCopies? copies;
    private readonly ILogger log;
    private ITimer? timer;
    private CancellationTokenSource? download;
    private bool started;

    /// <summary>
    /// Initializes a new instance of the <see cref="UpdateService"/> class.
    /// </summary>
    /// <param name="updater">The updater.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="copies">Finds other running copies; without it (a head that has only one) there are none.</param>
    /// <param name="logger">The log.</param>
    public UpdateService(
        IAppUpdater updater, ISettingsStore settings, TimeProvider clock, IRunningAppCopies? copies = null, ILogger<UpdateService>? logger = null)
    {
        this.updater = updater;
        this.settings = settings;
        this.clock = clock;
        this.copies = copies;
        log = (ILogger?)logger ?? NullLogger.Instance;
    }

    /// <summary>
    /// Raised when anything below changed.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Raised when an automatic check found a release that wasn't announced or skipped before: show the toast.
    /// </summary>
    public event EventHandler<AvailableUpdate>? Announced;

    /// <summary>
    /// Gets a value indicating whether this build can update itself (installed or portable, not a development build).
    /// </summary>
    public bool CanUpdate => updater.CanUpdate;

    /// <summary>
    /// Gets the running version.
    /// </summary>
    public string CurrentVersion => updater.CurrentVersion;

    /// <summary>
    /// Gets a value indicating whether the running version is a prerelease (a Beta).
    /// </summary>
    public bool IsCurrentPrerelease => CurrentVersion.Contains('-', StringComparison.Ordinal);

    /// <summary>
    /// Gets where the update stands.
    /// </summary>
    public UpdateState State { get; private set; }

    /// <summary>
    /// Gets the newer release, or <see langword="null"/> while <see cref="State"/> is <see cref="UpdateState.None"/>.
    /// </summary>
    public AvailableUpdate? Update { get; private set; }

    /// <summary>
    /// Gets the download's percentage while <see cref="State"/> is <see cref="UpdateState.Downloading"/>.
    /// </summary>
    public int DownloadPercent { get; private set; }

    /// <summary>
    /// Gets why the last download failed, or <see langword="null"/> when it didn't (or a new one started).
    /// </summary>
    public UpdateDownloadFailure? DownloadFailure { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the restart waits for the running jobs to finish (D839).
    /// </summary>
    public bool IsWaitingForJobs { get; private set; }

    /// <summary>
    /// Gets a value indicating whether <see cref="Update"/> is the version the user skipped.
    /// </summary>
    public bool IsSkipped => Update is { } update && update.Version == settings.Get(UpdateSettings.SkippedVersion);

    /// <summary>
    /// Gets a value indicating whether the status bar and the Help menu show the update: it was found and not skipped,
    /// or it is downloading or ready.
    /// </summary>
    public bool HasPending => State is UpdateState.Downloading or UpdateState.Ready || (State == UpdateState.Available && !IsSkipped);

    /// <summary>
    /// Gets when the last check succeeded, or <see langword="null"/>.
    /// </summary>
    public DateTimeOffset? LastCheckedAt
        => DateTimeOffset.TryParse(settings.Get(UpdateSettings.LastCheckedAt), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? at : null;

    /// <summary>
    /// Starts the automatic checks. Call it once the main window is up (D837): the first check runs at once.
    /// </summary>
    public void Start()
    {
        lock (gate)
        {
            if (started || !updater.CanUpdate)
            {
                return;
            }

            started = true;
            if (updater.Downloaded is { } downloaded)
            {
                // Left by an earlier run that was closed while jobs ran; the installer applies it at the next start.
                Update = downloaded;
                State = UpdateState.Ready;
            }
        }

        settings.Changed += OnSettingChanged;
        RaiseChanged();
        _ = CheckInBackgroundAsync(force: true);
        timer = clock.CreateTimer(_ => _ = CheckInBackgroundAsync(force: false), null, Tick, Tick);
    }

    /// <summary>
    /// Checks now, for Help › Check for updates and Settings › Updates › Check now. Finds a skipped release too.
    /// </summary>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>The newer release, or <see langword="null"/> when the app is up to date.</returns>
    /// <exception cref="UpdateCheckException">The feed couldn't be read.</exception>
    public async Task<AvailableUpdate?> CheckNowAsync(CancellationToken cancellationToken = default)
    {
        var found = await CheckCoreAsync(cancellationToken).ConfigureAwait(false);

        // The user is looking at it now, so the toast stays away for this version.
        if (found is not null && HasPending)
        {
            settings.SetValue(UpdateSettings.AnnouncedVersion, found.Version);
        }

        return found;
    }

    /// <summary>
    /// Starts downloading <see cref="Update"/> in the background; closing the dialog doesn't stop it (D838).
    /// </summary>
    public void StartDownload()
    {
        AvailableUpdate update;
        CancellationTokenSource cancellation;
        lock (gate)
        {
            if (State != UpdateState.Available || Update is null)
            {
                return;
            }

            update = Update;
            State = UpdateState.Downloading;
            DownloadPercent = 0;
            DownloadFailure = null;
            download?.Dispose();
            download = cancellation = new CancellationTokenSource();
        }

        RaiseChanged();
        _ = DownloadAsync(update, cancellation.Token);
    }

    /// <summary>
    /// Stops the download; the partial file is deleted.
    /// </summary>
    public void CancelDownload()
    {
        lock (gate)
        {
            if (State == UpdateState.Downloading)
            {
                download?.Cancel();
            }
        }
    }

    /// <summary>
    /// Skips <see cref="Update"/>: nothing is announced until a newer release (D841).
    /// </summary>
    public void Skip()
    {
        if (Update is { } update && State == UpdateState.Available)
        {
            settings.SetValue(UpdateSettings.SkippedVersion, update.Version);
            RaiseChanged();
        }
    }

    /// <summary>
    /// Undoes <see cref="Skip"/>.
    /// </summary>
    public void StopSkipping()
    {
        settings.SetValue(UpdateSettings.SkippedVersion, string.Empty);
        RaiseChanged();
    }

    /// <summary>
    /// Sets whether the restart waits for the running jobs (D839).
    /// </summary>
    /// <param name="waiting">Whether it waits.</param>
    public void SetWaitingForJobs(bool waiting)
    {
        if (IsWaitingForJobs != waiting)
        {
            IsWaitingForJobs = waiting;
            RaiseChanged();
        }
    }

    /// <summary>
    /// Gets a value indicating whether the app should start again after its exit, into the downloaded update.
    /// </summary>
    public bool IsRestartRequested { get; private set; }

    /// <summary>
    /// Asks for the restart into the downloaded update at the exit that follows (D839); the desktop entry point applies
    /// it after the clean exit. Undo it with <see cref="CancelRestart"/> when the exit doesn't happen.
    /// </summary>
    /// <returns><see langword="true"/> when an update is ready to apply.</returns>
    public bool RequestRestart()
    {
        IsRestartRequested = State == UpdateState.Ready;
        return IsRestartRequested;
    }

    /// <summary>
    /// Tells whether another copy of the app runs, which installing an update would close (MFC-1249).
    /// </summary>
    /// <returns><see langword="true"/> when the update has to wait.</returns>
    public bool IsAnotherCopyRunning() => copies?.IsAnotherRunning() ?? false;

    /// <summary>
    /// Undoes <see cref="RequestRestart"/>, e.g. when closing the app was cancelled.
    /// </summary>
    public void CancelRestart() => IsRestartRequested = false;

    /// <summary>
    /// Hands the downloaded update to the installer, which applies it once this process has exited, and restarts the
    /// app when <see cref="RequestRestart"/> asked for it. The desktop entry point calls it last, after the clean exit
    /// (D851). An update downloaded while the app was quit with jobs running is applied too: quitting already stopped
    /// them, and their work resumes at the next start. While another copy runs the update stays, for the last copy to
    /// quit or a later start, also when that copy was started after Restart now (MFC-1249).
    /// </summary>
    public void ApplyAfterExit()
    {
        if (!updater.CanUpdate || updater.Downloaded is not { } update)
        {
            return;
        }

        if (IsAnotherCopyRunning())
        {
            LogApplyPostponed(log, update.Version);
            return;
        }

        try
        {
            settings.SetValue(UpdateSettings.ApplyingVersion, update.Version);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only the failure toast at the next start depends on it.
            LogApplyNotRecorded(log, ex);
        }

        try
        {
            updater.ApplyAfterExit(IsRestartRequested);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // The app is closing anyway; the installer applies the package at the next start, and the next start tells
            // the user if it didn't.
            LogApplyNotStarted(log, ex);
        }
    }

    /// <summary>
    /// Tells, once, whether the update handed to the installer at the last exit failed to apply (D841): the app still
    /// runs an older version.
    /// </summary>
    /// <returns>The running version when the update wasn't applied; otherwise <see langword="null"/>.</returns>
    public string? TakeApplyFailure()
    {
        var applying = settings.Get(UpdateSettings.ApplyingVersion);
        if (applying.Length == 0)
        {
            return null;
        }

        settings.SetValue(UpdateSettings.ApplyingVersion, string.Empty);
        if (!updater.CanUpdate || applying == updater.CurrentVersion)
        {
            return null;
        }

        LogApplyFailed(log, applying, updater.CurrentVersion);
        return updater.CurrentVersion;
    }

    /// <summary>
    /// Tells, once per version, whether this is the first start after an update, and remembers this version (D842).
    /// </summary>
    /// <returns>The version updated to, or <see langword="null"/> on any other start.</returns>
    public string? TakeUpdatedTo()
    {
        if (!updater.CanUpdate)
        {
            return null;
        }

        var current = updater.CurrentVersion;
        var last = settings.Get(UpdateSettings.LastRunVersion);
        if (last == current)
        {
            return null;
        }

        settings.SetValue(UpdateSettings.LastRunVersion, current);

        // The very first start after installing has nothing to say.
        return last.Length == 0 ? null : current;
    }

    /// <summary>
    /// Gets the release notes of the running version, for What's new after an update.
    /// </summary>
    /// <returns>The notes as Markdown, or <see langword="null"/>.</returns>
    public string? CurrentReleaseNotes() => updater.CurrentReleaseNotes();

    /// <inheritdoc />
    public void Dispose()
    {
        settings.Changed -= OnSettingChanged;
        timer?.Dispose();
        lock (gate)
        {
            download?.Cancel();
            download?.Dispose();
            download = null;
        }

        checking.Dispose();
    }

    private async Task<AvailableUpdate?> CheckCoreAsync(CancellationToken cancellationToken)
    {
        await checking.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var found = await updater.CheckAsync(settings.Get(UpdateSettings.Channel), cancellationToken).ConfigureAwait(false);
            settings.SetValue(UpdateSettings.LastCheckedAt, clock.GetUtcNow().ToString("o", CultureInfo.InvariantCulture));
            lock (gate)
            {
                // A download under way or done isn't replaced; it's applied first, and the next check finds what's newer.
                if (State is UpdateState.None or UpdateState.Available)
                {
                    Update = found;
                    State = found is null ? UpdateState.None : UpdateState.Available;
                    DownloadFailure = null;
                }
            }

            LogChecked(log, updater.CurrentVersion, found?.Version);
            RaiseChanged();
            return found;
        }
        finally
        {
            checking.Release();
        }
    }

    private async Task CheckInBackgroundAsync(bool force)
    {
        try
        {
            if (!settings.Get(UpdateSettings.CheckAutomatically)
                || State is UpdateState.Downloading or UpdateState.Ready
                || (!force && LastCheckedAt is { } last && clock.GetUtcNow() - last < CheckInterval))
            {
                return;
            }

            var found = await CheckCoreAsync(CancellationToken.None).ConfigureAwait(false);
            if (found is not null && HasPending && settings.Get(UpdateSettings.AnnouncedVersion) != found.Version)
            {
                settings.SetValue(UpdateSettings.AnnouncedVersion, found.Version);
                Announced?.Invoke(this, found);
            }
        }
        catch (Exception ex) when (ex is UpdateCheckException or IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            // D841: a failed background check is only logged; the next tick tries again once it's due.
            LogBackgroundCheckFailed(log, ex);
        }
    }

    private async Task DownloadAsync(AvailableUpdate update, CancellationToken cancellationToken)
    {
        UpdateState next;
        try
        {
            await updater.DownloadAsync(update, new PercentProgress(this), cancellationToken).ConfigureAwait(false);
            LogDownloaded(log, update.Version);
            next = UpdateState.Ready;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            LogDownloadCancelled(log, update.Version);
            next = UpdateState.Available;
        }
        catch (UpdateDownloadException ex)
        {
            LogDownloadFailed(log, update.Version, ex.Failure, ex);
            DownloadFailure = ex.Failure;
            next = UpdateState.Available;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            LogDownloadFailed(log, update.Version, UpdateDownloadFailure.Network, ex);
            DownloadFailure = UpdateDownloadFailure.Network;
            next = UpdateState.Available;
        }
        catch (Exception ex)
        {
            // Any other failure (a corrupt package) must end the download, not leave it "Downloading".
            LogDownloadFailed(log, update.Version, UpdateDownloadFailure.Network, ex);
            DownloadFailure = UpdateDownloadFailure.Network;
            next = UpdateState.Available;
        }

        lock (gate)
        {
            if (State == UpdateState.Downloading)
            {
                State = next;
            }
        }

        RaiseChanged();
    }

    private void ReportPercent(int percent)
    {
        var value = Math.Clamp(percent, 0, 100);
        if (State == UpdateState.Downloading && value != DownloadPercent)
        {
            DownloadPercent = value;
            RaiseChanged();
        }
    }

    private void OnSettingChanged(object? sender, SettingChangedEventArgs e)
    {
        // A new channel takes effect at once (D840); turning checks back on checks if one is due.
        if (e.Setting == UpdateSettings.Channel)
        {
            lock (gate)
            {
                // A release found on the old channel isn't offered on the new one, also while checks are off.
                if (State == UpdateState.Available)
                {
                    Update = null;
                    State = UpdateState.None;
                    DownloadFailure = null;
                }
            }

            RaiseChanged();
            _ = CheckInBackgroundAsync(force: true);
        }
        else if (e.Setting == UpdateSettings.CheckAutomatically)
        {
            _ = CheckInBackgroundAsync(force: false);
        }
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    [LoggerMessage(Level = LogLevel.Information, Message = "Update {Version} isn't installed now: another copy of the app is running")]
    private static partial void LogApplyPostponed(ILogger logger, string version);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The update to apply couldn't be recorded")]
    private static partial void LogApplyNotRecorded(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The installer couldn't be started to apply the update")]
    private static partial void LogApplyNotStarted(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Update {Version} wasn't applied; still running {Current}")]
    private static partial void LogApplyFailed(ILogger logger, string version, string current);

    [LoggerMessage(Level = LogLevel.Information, Message = "Checked for updates: running {Current}, newest {Found}")]
    private static partial void LogChecked(ILogger logger, string current, string? found);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The automatic update check failed")]
    private static partial void LogBackgroundCheckFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Update {Version} downloaded and verified")]
    private static partial void LogDownloaded(ILogger logger, string version);

    [LoggerMessage(Level = LogLevel.Information, Message = "The download of update {Version} was cancelled")]
    private static partial void LogDownloadCancelled(ILogger logger, string version);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The download of update {Version} failed: {Failure}")]
    private static partial void LogDownloadFailed(ILogger logger, string version, UpdateDownloadFailure failure, Exception exception);

    // Progress<T> would post to a captured context; the service raises Changed on any thread anyway.
    private sealed class PercentProgress(UpdateService owner) : IProgress<int>
    {
        public void Report(int value) => owner.ReportPercent(value);
    }
}
