using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Browsing;

namespace MediaFileClassifier.Ui.ViewModels.Details;

/// <summary>
/// What the match bar's button does.
/// </summary>
public enum MatchBarAction
{
    /// <summary>
    /// No button: an animated image, or a file that is offline or missing (the strip says why).
    /// </summary>
    None,

    /// <summary>
    /// Back to start / Go to match, in the in-app player (D886).
    /// </summary>
    Seek,

    /// <summary>
    /// Open in player, which opens the default app and copies the time (D887).
    /// </summary>
    OpenInPlayer,
}

/// <summary>
/// The match bar under the preview of a search result with a known moment (E09-S06-T03, D886): "Matched at 1:24 ·
/// Visual match" with Back to start / Go to match, or Open in player without in-app playback (D887). It shows only
/// while the result list comes from a search.
/// </summary>
/// <param name="localizer">UI strings.</param>
public sealed partial class MatchBarViewModel(Localizer localizer) : ViewModelBase
{
    /// <summary>
    /// How long before the moment the player opens, so matched words aren't cut off (D886).
    /// </summary>
    public static readonly TimeSpan Lead = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Gets or sets what seeks the in-app player, paused. Set by the panel.
    /// </summary>
    public Action<TimeSpan>? SeekTo { get; set; }

    /// <summary>
    /// Gets or sets the keyframe strip's Open in player command, which opens the default app and copies the chosen
    /// time (D887). Set by the panel.
    /// </summary>
    public System.Windows.Input.ICommand? OpenInPlayerCommand { get; set; }

    /// <summary>
    /// Gets the moment shown, or <see langword="null"/> when the bar is hidden.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVisible), nameof(IsTranscript), nameof(Text), nameof(AccessibleName), nameof(ToggleText), nameof(ToggleName))]
    public partial MatchMoment? Moment { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the moment is a frame of an animated image ("Best frame at 0:03").
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text), nameof(AccessibleName))]
    public partial bool IsAnimation { get; private set; }

    /// <summary>
    /// Gets or sets what the button does. Set by the panel as playback becomes available or not.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSeek), nameof(ShowsOpenInPlayer), nameof(AccessibleName))]
    public partial MatchBarAction Action { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the player can seek now: not while it's still opening. Set by the panel.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleCommand))]
    public partial bool CanSeek { get; set; }

    /// <summary>
    /// Gets a value indicating whether the player was sent back to the start, so the button reads "Go to match".
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleText), nameof(ToggleName))]
    public partial bool IsAtStart { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the bar shows.
    /// </summary>
    public bool IsVisible => Moment is not null;

    /// <summary>
    /// Gets a value indicating whether the moment is where words were said, so the bar shows the speech icon.
    /// </summary>
    public bool IsTranscript => Moment?.Kind == MomentKind.Transcript;

    /// <summary>
    /// Gets a value indicating whether Back to start / Go to match shows.
    /// </summary>
    public bool ShowsSeek => Action == MatchBarAction.Seek;

    /// <summary>
    /// Gets a value indicating whether Open in player shows.
    /// </summary>
    public bool ShowsOpenInPlayer => Action == MatchBarAction.OpenInPlayer;

    /// <summary>
    /// Gets the bar's text, e.g. "Matched at 1:24 · Visual match", or <see langword="null"/> when hidden.
    /// </summary>
    public string? Text => Moment is not { } moment
        ? null
        : localizer.Format(
            IsAnimation ? "Match_Bar_BestFrame" : moment.Kind == MomentKind.Transcript ? "Match_Bar_MomentTranscript" : "Match_Bar_MomentVisual",
            Format.Timestamp(moment.Time));

    /// <summary>
    /// Gets what screen readers announce when the bar appears: that the video opened at the moment, or the text.
    /// </summary>
    public string? AccessibleName => Moment is { } moment && Action == MatchBarAction.Seek
        ? localizer.Format("Match_Announce_Opened", Format.Timestamp(moment.Time))
        : Text;

    /// <summary>
    /// Gets the toggle's text: "Back to start", or "Go to match" after it.
    /// </summary>
    public string ToggleText => localizer.Get(IsAtStart ? "Match_Bar_GoToMatch" : "Match_Bar_BackToStart");

    /// <summary>
    /// Gets the toggle's accessible name, with the time it goes to, e.g. "Go to match, 1:24".
    /// </summary>
    public string ToggleName => IsAtStart
        ? localizer.Format("Match_Bar_GoToMatchName", Format.Timestamp(Moment?.Time ?? TimeSpan.Zero))
        : localizer.Format("Match_Bar_BackToStartName", Format.Timestamp(TimeSpan.Zero));

    /// <summary>
    /// Gets where the player opens for a moment: <see cref="Lead"/> before it, not before the start.
    /// </summary>
    /// <param name="moment">The moment.</param>
    /// <returns>The time to open at.</returns>
    public static TimeSpan OpeningTime(TimeSpan moment) => moment > Lead ? moment - Lead : TimeSpan.Zero;

    /// <summary>
    /// Shows a result's moment, or hides the bar.
    /// </summary>
    /// <param name="moment">The moment, or <see langword="null"/> to hide.</param>
    /// <param name="isAnimation">Whether the item is an animated image.</param>
    public void Show(MatchMoment? moment, bool isAnimation)
    {
        IsAtStart = false;
        IsAnimation = isAnimation;
        Moment = moment;
    }

    [RelayCommand(CanExecute = nameof(CanSeek))]
    private void Toggle()
    {
        if (Moment is not { } moment)
        {
            return;
        }

        IsAtStart = !IsAtStart;
        SeekTo?.Invoke(IsAtStart ? TimeSpan.Zero : OpeningTime(moment.Time));
    }
}
