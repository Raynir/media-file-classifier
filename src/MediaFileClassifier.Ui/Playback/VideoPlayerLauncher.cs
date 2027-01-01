using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Playback;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.Settings;
using MediaFileClassifier.UseCases.Common.Notifications;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Playback;

/// <summary>
/// "Open in player" (E14-S10): starts the chosen player at a moment, or opens the Windows default app and copies the
/// time, which it can't be told (D026).
/// </summary>
/// <param name="localizer">UI strings.</param>
/// <param name="settings">The player settings; without them the default app is used.</param>
/// <param name="players">Finds and starts players; a platform without them uses the default app.</param>
/// <param name="platform">Opens the default app.</param>
/// <param name="clipboard">Takes the time for the default app.</param>
/// <param name="notifications">Says that the time was copied, or that the player didn't start.</param>
/// <param name="settingsWindow">Opens the setting from the failure message.</param>
/// <param name="logger">Logs what couldn't be opened.</param>
public sealed partial class VideoPlayerLauncher(
    Localizer localizer,
    ISettingsStore? settings = null,
    IExternalPlayers? players = null,
    IPlatformServices? platform = null,
    ITextClipboard? clipboard = null,
    INotificationService? notifications = null,
    Lazy<SettingsWindowPresenter>? settingsWindow = null,
    ILogger<VideoPlayerLauncher>? logger = null)
{
    private readonly ILogger logger = logger ?? NullLogger<VideoPlayerLauncher>.Instance;

    /// <summary>
    /// Gets the chosen player.
    /// </summary>
    public VideoPlayerKind Kind => players is null || settings is null
        ? VideoPlayerKind.Default
        : settings.Get(KnownSettings.VideoPlayer);

    /// <summary>
    /// Gets a value indicating whether a player other than the Windows default app is chosen.
    /// </summary>
    public bool IsExternal => Kind != VideoPlayerKind.Default;

    /// <summary>
    /// Gets what the chosen player is called.
    /// </summary>
    public string PlayerName => Kind switch
    {
        VideoPlayerKind.Vlc => "VLC",
        VideoPlayerKind.Mpv => "mpv",
        VideoPlayerKind.Mpchc => "MPC-HC",
        VideoPlayerKind.Custom => CustomName(),
        _ => string.Empty,
    };

    /// <summary>
    /// Gets the text of the "Open in player" buttons: it names a chosen player.
    /// </summary>
    public string ButtonText => IsExternal
        ? localizer.Format("Player_OpenIn", PlayerName)
        : localizer.Get("Keyframes_OpenInPlayer");

    /// <summary>
    /// Gets what a screen reader says for a button that opens at a moment.
    /// </summary>
    /// <param name="moment">The moment, or <see langword="null"/> for the start.</param>
    /// <param name="external">Whether a chosen player opens it; <see langword="false"/> for what isn't a video.</param>
    /// <returns>The name.</returns>
    public string AccessibleName(TimeSpan? moment, bool external = true)
    {
        var name = external && IsExternal ? PlayerName : localizer.Get("Player_Noun");
        return moment is { } time
            ? localizer.Format("Player_OpenAtName", name, Format.Timestamp(time))
            : localizer.Format("Player_OpenName", name);
    }

    /// <summary>
    /// Opens a video in the chosen player, or in the Windows default app with the time copied.
    /// </summary>
    /// <param name="video">The video.</param>
    /// <param name="moment">Where to start, or <see langword="null"/> for the start; nothing is copied then.</param>
    /// <returns>A task that completes when the program was asked to start.</returns>
    public async Task OpenAsync(FileLocation video, TimeSpan? moment)
    {
        ArgumentNullException.ThrowIfNull(video);

        if (IsExternal)
        {
            await StartPlayerAsync(video, moment ?? TimeSpan.Zero);
            return;
        }

        await OpenDefaultAsync(video, moment);
    }

    /// <summary>
    /// Starts the chosen player, which must not be the default app. A player that can't start says so and offers the
    /// default app; nothing else opens by itself.
    /// </summary>
    /// <param name="video">The video.</param>
    /// <param name="moment">Where to start.</param>
    /// <returns>A task that completes when the player was asked to start.</returns>
    public async Task StartPlayerAsync(FileLocation video, TimeSpan moment)
    {
        ArgumentNullException.ThrowIfNull(video);

        if (!IsExternal)
        {
            return;
        }

        var name = PlayerName;
        var result = await TryStartAsync(video, moment);
        if (result is null)
        {
            return;
        }

        if (result != ExternalPlayerStart.Started)
        {
            var key = result == ExternalPlayerStart.ProgramNotFound ? "Player_NotFound" : "Player_CouldNotStart";
            notifications?.Notify(new Notification(
                localizer.Format(key, name),
                NotificationSeverity.Error,
                new NotificationAction(localizer.Get("Player_UseDefault"), () => OpenDefaultAsync(video, moment > TimeSpan.Zero ? moment : null)),
                Key: "external-player")
            {
                SecondAction = settingsWindow is null
                    ? null
                    : new NotificationAction(localizer.Get("Player_Settings"), () =>
                    {
                        settingsWindow.Value.Show(SettingCategories.General);
                        return Task.CompletedTask;
                    }),
            });
        }
    }

    /// <summary>
    /// Starts the chosen player, and leaves it to the caller to say how it went.
    /// </summary>
    /// <param name="video">The video.</param>
    /// <param name="moment">Where to start.</param>
    /// <returns>How it went; <see langword="null"/> with no external player, or when the video is gone.</returns>
    public async Task<ExternalPlayerStart?> TryStartAsync(FileLocation video, TimeSpan moment)
    {
        ArgumentNullException.ThrowIfNull(video);

        if (!IsExternal)
        {
            return null;
        }

        try
        {
            return ResolveProgram() is { } program
                ? await players!.StartAsync(new ExternalPlayerLaunch(program, Arguments(), video, moment))
                : ExternalPlayerStart.ProgramNotFound;
        }
        catch (FileNotFoundException ex)
        {
            // The video went away since the last scan; the next one marks it Missing.
            LogOpenFailed(logger, video.RelativePath, ex);
            return null;
        }
    }

    // A preset whose program moved is looked for again, and remembered.
    private string? ResolveProgram()
    {
        var path = settings!.Get(KnownSettings.VideoPlayerPath);
        if (players!.Exists(path))
        {
            return path;
        }

        if (players.Find(Kind) is not { } found)
        {
            // A custom player is only where the user says.
            return null;
        }

        settings.SetValue(KnownSettings.VideoPlayerPath, found);
        return found;
    }

    private string Arguments() => ExternalPlayerTemplate.Preset(Kind) ?? settings!.Get(KnownSettings.VideoPlayerArguments);

    private string CustomName()
    {
        var name = settings!.Get(KnownSettings.VideoPlayerName).Trim();
        if (name.Length > 0)
        {
            return name;
        }

        var program = Path.GetFileNameWithoutExtension(settings.Get(KnownSettings.VideoPlayerPath));
        return program.Length > 0 ? program : localizer.Get("Player_Noun");
    }

    private async Task OpenDefaultAsync(FileLocation video, TimeSpan? moment)
    {
        if (platform is null)
        {
            return;
        }

        try
        {
            await platform.OpenWithDefaultAppAsync(video);
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            LogOpenFailed(logger, video.RelativePath, ex);
            return;
        }

        if (moment is not { } time || clipboard is null)
        {
            return;
        }

        try
        {
            await clipboard.SetTextAsync(Format.Timestamp(time));

            // The only answer to the click, so it shows with informational notifications off too.
            notifications?.Notify(new Notification(
                localizer.Format("Keyframes_MomentCopied", Format.Timestamp(time)), AlwaysShow: true));
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            LogOpenFailed(logger, video.RelativePath, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't open {Path} in a player")]
    private static partial void LogOpenFailed(ILogger logger, string path, Exception exception);
}
