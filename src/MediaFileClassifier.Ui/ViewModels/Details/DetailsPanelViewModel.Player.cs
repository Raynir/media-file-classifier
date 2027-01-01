using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.UseCases.Browsing.ItemLocation;

namespace MediaFileClassifier.Ui.ViewModels.Details;

/// <summary>
/// "Open in player" in the details panel (E14-S10): the button under the in-app player, the keyframe strip's and the
/// match bar's buttons, and the command for the shown video.
/// </summary>
public sealed partial class DetailsPanelViewModel
{
    /// <summary>
    /// Gets the text of the "Open in player" buttons, which names a chosen player.
    /// </summary>
    public string PlayerButtonText => player is not null && Item is { MediaType: MediaType.Video }
        ? player.ButtonText
        : localizer.Get("Keyframes_OpenInPlayer");

    /// <summary>
    /// Gets what a screen reader says for those buttons.
    /// </summary>
    public string? PlayerButtonName => Item is { MediaType: MediaType.Video }
        ? player?.AccessibleName(CurrentMoment)
        : player?.AccessibleName(Strip?.Moment, external: false);

    /// <summary>
    /// Gets a value indicating whether the in-app player has its own "Open in player" button. Without in-app playback the
    /// keyframe strip and the match bar have it.
    /// </summary>
    public bool ShowsPlayerBarButton => player is not null
        && !IsBulk
        && Item is { MediaType: MediaType.Video, Location.Availability: ItemAvailability.Available }
        && Video is { IsActive: true, FailureText: null }
        && Strip is not { IsFallback: true };

    // The moment "Open in player" opens at: where the in-app player is, else the chosen keyframe, else the search match
    // (a second before it, as in the app, D886), else the start.
    private TimeSpan? CurrentMoment
    {
        get
        {
            if (Strip is not { IsFallback: true } && Video is { IsActive: true, IsReady: true, FailureText: null } video)
            {
                return video.Position > TimeSpan.Zero ? video.Position : null;
            }

            if (Strip?.ChosenMoment is { } chosen)
            {
                return chosen;
            }

            var match = MatchBar.Moment?.Time ?? Strip?.BestMoment;
            return match is { } time ? MatchBarViewModel.OpeningTime(time) : null;
        }
    }

    /// <summary>
    /// Gets where "Open in player" opens a video: the panel's current moment for the item it shows, else the search
    /// match, else the start.
    /// </summary>
    /// <param name="itemId">The video.</param>
    /// <returns>The moment, or <see langword="null"/> for the start.</returns>
    public TimeSpan? PlayerMomentOf(Id<MediaItem> itemId)
    {
        if (Item?.Id == itemId)
        {
            return CurrentMoment;
        }

        return annotations?.GetMatch(itemId)?.BestMoment is { } match ? MatchBarViewModel.OpeningTime(match.Time) : null;
    }

    /// <summary>
    /// Opens a video in the player at <see cref="PlayerMomentOf"/>, and pauses in-app playback.
    /// </summary>
    /// <param name="itemId">The video.</param>
    /// <param name="location">Its file.</param>
    /// <returns>A task that completes when the program was asked to start.</returns>
    public async Task OpenInPlayerAsync(Id<MediaItem> itemId, ItemLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);

        if (player is null || location.Availability != ItemAvailability.Available)
        {
            return;
        }

        var shown = Item?.Id == itemId;

        // Without in-app playback the strip says under the video that the time was copied.
        if (shown && !player.IsExternal && Strip is { CanOpenPlayer: true } strip)
        {
            await strip.OpenInPlayerAsync();
            return;
        }

        var moment = PlayerMomentOf(itemId);
        if (shown)
        {
            Video?.Pause();
        }

        await player.OpenAsync(location.Location, moment);
    }

    [RelayCommand]
    private Task OpenShownInPlayerAsync() => Item is { Location: { } location } item
        ? OpenInPlayerAsync(item.Id, location)
        : Task.CompletedTask;

    // A chosen player opens from the strip and the match bar too; the default app stays the strip's own way.
    private async Task<bool> OpenStripInExternalPlayerAsync()
    {
        if (player is not { IsExternal: true }
            || Item is not { MediaType: MediaType.Video, Location: { Availability: ItemAvailability.Available } location } item)
        {
            return false;
        }

        await OpenInPlayerAsync(item.Id, location);
        return true;
    }

    private void OnPlayerSettingChanged(object? sender, SettingChangedEventArgs e)
    {
        if (e.Setting == KnownSettings.VideoPlayer || e.Setting == KnownSettings.VideoPlayerName
            || e.Setting == KnownSettings.VideoPlayerPath)
        {
            UiDispatch.Post(RefreshPlayerButtons);
        }
    }

    private void RefreshPlayerButtons()
    {
        OnPropertyChanged(nameof(PlayerButtonText));
        OnPropertyChanged(nameof(PlayerButtonName));
        OnPropertyChanged(nameof(ShowsPlayerBarButton));
    }
}
