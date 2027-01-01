using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Playback;

namespace MediaFileClassifier.Ui.ViewModels.Viewer;

/// <summary>
/// The slideshow (MFC-490): it goes through the results and starts over at the end. A picture stays for the interval, an
/// animation at least one loop, and a video plays to its end. The screen stays on meanwhile, and while a video plays.
/// </summary>
public sealed partial class ViewerViewModel
{
    /// <summary>
    /// The longest an animation stays when its loop is longer than the interval.
    /// </summary>
    internal static readonly TimeSpan LongestAnimation = TimeSpan.FromSeconds(30);

    private const int DefaultInterval = 5;

    private static readonly int[] IntervalChoices = [3, 5, 10, 20, 30];

    private CancellationTokenSource? step;
    private TaskCompletionSource? videoChanged;
    private IDisposable? screenOn;
    private int failures;
    private bool itemFailed;
    private bool videoWasPlaying;

    /// <summary>
    /// Gets the intervals to choose from, in seconds.
    /// </summary>
    public static IReadOnlyList<int> Intervals => IntervalChoices;

    /// <summary>
    /// Gets a value indicating whether a slideshow is on, running or paused.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsBars), nameof(ShowsSlideshowBar), nameof(SlideshowLabel))]
    public partial bool IsSlideshow { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the slideshow is paused.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SlideshowPauseLabel), nameof(SlideshowPauseText))]
    public partial bool IsSlideshowPaused { get; private set; }

    /// <summary>
    /// Gets how long a picture stays, in seconds; remembered.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IntervalText))]
    public partial int IntervalSeconds { get; private set; } = DefaultInterval;

    /// <summary>
    /// Gets a value indicating whether the viewer's usual bars show: the controls are shown and there's no slideshow.
    /// </summary>
    public bool ShowsBars => ControlsVisible && !IsSlideshow;

    /// <summary>
    /// Gets a value indicating whether the slideshow's bar shows.
    /// </summary>
    public bool ShowsSlideshowBar => ControlsVisible && IsSlideshow;

    /// <summary>
    /// Gets "Every 5 s".
    /// </summary>
    public string IntervalText => IntervalName(IntervalSeconds) + " ▾";

    /// <summary>
    /// Gets the name of the command that starts or stops the slideshow.
    /// </summary>
    public string SlideshowLabel => localizer.Get(IsSlideshow ? "Viewer_StopSlideshow" : "Viewer_StartSlideshow");

    /// <summary>
    /// Gets the name of the slideshow bar's first button.
    /// </summary>
    public string SlideshowPauseLabel => localizer.Get(IsSlideshowPaused ? "Viewer_StartSlideshow" : "Viewer_PauseSlideshow");

    /// <summary>
    /// Gets what is written on that button.
    /// </summary>
    public string SlideshowPauseText => localizer.Get(IsSlideshowPaused ? "Viewer_StartSlideshow" : "Viewer_Pause");

    /// <summary>
    /// Gets a task for the current step, for tests: it completes when the slideshow moved on or was interrupted.
    /// </summary>
    internal Task Stepping { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Gets a value indicating whether the shown item's time is running, for tests.
    /// </summary>
    internal bool IsTiming { get; private set; }

    /// <summary>
    /// Starts the slideshow, or stops it.
    /// </summary>
    /// <returns>A task that completes when it started or stopped.</returns>
    [RelayCommand]
    public async Task ToggleSlideshowAsync()
    {
        if (IsSlideshow)
        {
            StopSlideshow();
        }
        else
        {
            await StartSlideshowAsync();
        }
    }

    /// <summary>
    /// Starts the slideshow at the shown item, once the results are read. Does nothing with one item.
    /// </summary>
    /// <returns>A task that completes when it started.</returns>
    public async Task StartSlideshowAsync()
    {
        if (!IsOpen || IsSlideshow || session is not { Token: var token })
        {
            return;
        }

        await Sequencing;
        if (token.IsCancellationRequested || IsSlideshow || !CanNavigate)
        {
            return;
        }

        failures = 0;
        IsSlideshowPaused = false;
        IsSlideshow = true;
        Zoom(ViewerZoom.Fit);

        // The bar shows on a mouse move only.
        HoldControls = false;
        StopHiding();
        ControlsVisible = false;
        ArmSlideshow();
        UpdateScreenHold();
    }

    /// <summary>
    /// Stops the slideshow; the item stays, with the usual controls.
    /// </summary>
    public void StopSlideshow()
    {
        if (!IsSlideshow)
        {
            return;
        }

        StopStep();
        IsSlideshow = false;
        IsSlideshowPaused = false;
        UpdateScreenHold();
        ShowControls();
    }

    /// <summary>
    /// Pauses the slideshow, with its video or animation, or goes on with it.
    /// </summary>
    [RelayCommand]
    public void ToggleSlideshowPause()
    {
        if (!IsSlideshow)
        {
            return;
        }

        if (IsSlideshowPaused)
        {
            ResumeSlideshow();
        }
        else
        {
            PauseSlideshow();
        }
    }

    /// <summary>
    /// Pauses a running slideshow, e.g. when the picture is zoomed.
    /// </summary>
    public void PauseSlideshow()
    {
        if (!IsSlideshow || IsSlideshowPaused)
        {
            return;
        }

        StopStep();
        IsSlideshowPaused = true;
        if (Animation is { IsPlaying: true } animation)
        {
            animation.TogglePlay();
        }

        Video?.Pause();
        UpdateScreenHold();
    }

    /// <summary>
    /// Stops the slideshow if there is one, or else leaves the viewer.
    /// </summary>
    public void Escape()
    {
        if (IsSlideshow)
        {
            StopSlideshow();
        }
        else
        {
            Close();
        }
    }

    /// <summary>
    /// Chooses how long a picture stays, and remembers it.
    /// </summary>
    /// <param name="seconds">One of <see cref="Intervals"/>.</param>
    public void SetInterval(int seconds)
    {
        if (!IntervalChoices.Contains(seconds) || seconds == IntervalSeconds)
        {
            return;
        }

        IntervalSeconds = seconds;
        settings.Update(current => current with { ViewerSlideshowSeconds = seconds });
        if (IsSlideshow && !IsSlideshowPaused)
        {
            ArmSlideshow();
        }
    }

    /// <summary>
    /// Gets "Every 5 s" for one of the choices.
    /// </summary>
    /// <param name="seconds">The interval.</param>
    /// <returns>Its name.</returns>
    internal string IntervalName(int seconds) => localizer.Format("Viewer_Interval", seconds);

    private void ResumeSlideshow()
    {
        IsSlideshowPaused = false;
        Zoom(ViewerZoom.Fit);
        if (Animation is { IsPlaying: false } animation)
        {
            animation.TogglePlay();
        }

        ArmSlideshow();
        UpdateScreenHold();
    }

    private void ReadInterval()
    {
        var seconds = settings.Current.ViewerSlideshowSeconds;
        IntervalSeconds = IntervalChoices.Contains(seconds) ? seconds : DefaultInterval;
    }

    private Task StayAsync(TimeSpan time, CancellationToken token)
    {
        var stay = Task.Delay(time, clock, token);
        IsTiming = true;
        return stay;
    }

    private void StopStep()
    {
        IsTiming = false;
        step?.Cancel();
        step?.Dispose();
        step = null;
        videoChanged = null;
    }

    // Starts the shown item's time over.
    private void ArmSlideshow()
    {
        StopStep();
        if (!IsSlideshow || IsSlideshowPaused)
        {
            return;
        }

        step = new CancellationTokenSource();
        Stepping = StepAsync(step.Token);
    }

    private async Task StepAsync(CancellationToken token)
    {
        try
        {
            // The time starts when the item is shown, not when it was asked for.
            await Loading.WaitAsync(token);
            if (Item is not { } item)
            {
                return;
            }

            if (itemFailed)
            {
                await StayAsync(TimeSpan.FromSeconds(IntervalSeconds), token);
            }
            else if (item.MediaType == MediaType.Video && Video is { } video)
            {
                await PlayToEndAsync(video, token);
            }
            else
            {
                await StayAsync(StayTime(TimeSpan.FromSeconds(IntervalSeconds), Animation?.LoopDuration ?? TimeSpan.Zero), token);
            }

            token.ThrowIfCancellationRequested();

            // A video can fail while it plays, so this is asked after its turn.
            failures = itemFailed ? failures + 1 : 0;
            if (sequence is not { } items)
            {
                return;
            }

            // The others were removed meanwhile: one item is no slideshow.
            if (items.Count < 2)
            {
                StopSlideshow();
                return;
            }

            if (failures >= items.Count)
            {
                StopSlideshow();
                ShowNotice("Viewer_NothingToShow");
                return;
            }

            await GoToAsync((items.Index + 1) % items.Count, fromSlideshow: true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Paused, stopped, moved by hand or closed.
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogActionFailed(logger, ex);
            StopSlideshow();
        }
    }

    /// <summary>
    /// How long a picture or animation stays: the interval, or one loop of the animation if that's longer, up to
    /// <see cref="LongestAnimation"/>.
    /// </summary>
    /// <param name="interval">The chosen interval.</param>
    /// <param name="loop">One loop of the animation, or zero for a still picture.</param>
    /// <returns>The time.</returns>
    internal static TimeSpan StayTime(TimeSpan interval, TimeSpan loop)
    {
        if (loop <= interval)
        {
            return interval;
        }

        return loop < LongestAnimation ? loop : LongestAnimation;
    }

    private async Task PlayToEndAsync(Details.VideoPlayerViewModel video, CancellationToken token)
    {
        var asked = false;

        // Ended before its turn, e.g. watched and then the slideshow started: play it again.
        var again = video.State == PlaybackState.Ended;
        while (true)
        {
            var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            videoChanged = changed;
            again &= video.State == PlaybackState.Ended;
            if (itemFailed || video.State == PlaybackState.Failed || (video.State == PlaybackState.Ended && !again))
            {
                break;
            }

            if (!asked && (again || video.State == PlaybackState.Paused) && video.TogglePlayCommand.CanExecute(null))
            {
                asked = true;
                video.TogglePlayCommand.Execute(null);
                continue;
            }

            asked |= video.State == PlaybackState.Playing;
            await changed.Task.WaitAsync(token);
        }

        // A video that doesn't play stays as long as a picture, so its message can be read.
        if (itemFailed || video.State == PlaybackState.Failed)
        {
            itemFailed = true;
            await StayAsync(TimeSpan.FromSeconds(IntervalSeconds), token);
        }
    }

    // Also tells the screen hold, and the slideshow, what the video does.
    private void OnVideoStateChanged()
    {
        var playing = Video is { IsPlaying: true };

        // Paused by the player itself, e.g. a click on it: the slideshow waits with it.
        var pausedByUser = videoWasPlaying && Video is { State: PlaybackState.Paused };
        videoWasPlaying = playing;
        if (pausedByUser)
        {
            PauseSlideshow();
        }

        videoChanged?.TrySetResult();
        UpdateScreenHold();
    }

    private void UpdateScreenHold()
    {
        var wanted = !disposed && IsOpen && ((IsSlideshow && !IsSlideshowPaused) || Video is { IsPlaying: true });
        if (wanted == (screenOn is not null))
        {
            return;
        }

        try
        {
            if (wanted)
            {
                screenOn = platform?.KeepScreenOn();
            }
            else
            {
                var held = screenOn;
                screenOn = null;
                held?.Dispose();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The screen's timeout then applies; the viewer goes on.
            LogActionFailed(logger, ex);
        }
    }

    private void ReleaseScreenHold()
    {
        var held = screenOn;
        screenOn = null;
        held?.Dispose();
    }

    partial void OnControlsVisibleChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowsBars));
        OnPropertyChanged(nameof(ShowsSlideshowBar));
    }
}
