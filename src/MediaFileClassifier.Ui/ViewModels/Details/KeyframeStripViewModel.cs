using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.UseCases.Browsing.ItemDetails;
using MediaFileClassifier.UseCases.Browsing.ItemKeyframes;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Details;

/// <summary>
/// The keyframe strip under the preview of a video or an animated image (E14-S13-T01), and the moment chosen in it.
/// Choosing a frame raises <see cref="Chosen"/>, where the panel seeks the in-app player. With no in-app playback
/// (D026) the moment is only selected: "Open in player" then opens the file and copies the time (E14-S13-T02).
/// </summary>
public sealed partial class KeyframeStripViewModel : ViewModelBase, IDisposable
{
    private readonly ISender? sender;
    private readonly KeyframePictureLoader? pictures;
    private readonly ITextClipboard? clipboard;
    private readonly Localizer localizer;
    private readonly ILogger logger;

    // The keyframes that have a container in the strip now: only their pictures are held (MFC-1246).
    private readonly HashSet<KeyframeViewModel> onScreen = [];
    private CancellationTokenSource? loading;
    private int loads;
    private ItemDetails? shown;

    /// <summary>
    /// Initializes a new instance of the <see cref="KeyframeStripViewModel"/> class.
    /// </summary>
    /// <param name="sender">Sends the keyframes query, or <see langword="null"/> for an empty strip.</param>
    /// <param name="pictures">Loads the keyframes' pictures, or <see langword="null"/> to show times only.</param>
    /// <param name="clipboard">Takes the chosen time when the file opens in the default app.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="logger">Logs keyframes that couldn't be loaded.</param>
    public KeyframeStripViewModel(
        ISender? sender,
        KeyframePictureLoader? pictures,
        ITextClipboard? clipboard,
        Localizer localizer,
        ILogger<KeyframeStripViewModel>? logger = null)
    {
        this.sender = sender;
        this.pictures = pictures;
        this.clipboard = clipboard;
        this.localizer = localizer;
        this.logger = logger ?? NullLogger<KeyframeStripViewModel>.Instance;
    }

    /// <summary>
    /// Raised on the UI thread when the user chooses a keyframe, with its time.
    /// </summary>
    public event EventHandler<TimeSpan>? Chosen;

    /// <summary>
    /// Gets or sets what opens the file in the default app (the item's open command). Set by the panel.
    /// </summary>
    public Action? OpenPlayer { get; set; }

    /// <summary>
    /// Gets or sets what opens a chosen external player instead (E14-S10); <see langword="false"/> means the default app
    /// is chosen. Set by the panel.
    /// </summary>
    public Func<Task<bool>>? OpenExternal { get; set; }

    /// <summary>
    /// Gets or sets where "Open in player" opens at, when the panel knows more than the chosen keyframe, e.g. a search
    /// match.
    /// </summary>
    public Func<TimeSpan?>? MomentToOpen { get; set; }

    /// <summary>
    /// Gets a value indicating whether the strip is shown: for a video or an animated image.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(CanOpenPlayer), nameof(ShowsOpenInPlayer), nameof(UnavailableNote))]
    public partial bool IsVisible { get; private set; }

    /// <summary>
    /// Gets the keyframes, in time order.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKeyframes), nameof(IsEmpty))]
    public partial IReadOnlyList<KeyframeViewModel> Keyframes { get; private set; } = [];

    /// <summary>
    /// Gets a value indicating whether there are keyframes to show.
    /// </summary>
    public bool HasKeyframes => Keyframes.Count > 0;

    /// <summary>
    /// Gets a value indicating whether one of the keyframes is the best match. Every frame then keeps a line for the
    /// tag, so the strip's height doesn't change as it scrolls.
    /// </summary>
    [ObservableProperty]
    public partial bool HasBestMatch { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the strip is shown with nothing in it: not analysed yet, or loading.
    /// </summary>
    public bool IsEmpty => IsVisible && IsLoaded && !HasKeyframes;

    /// <summary>
    /// Gets a value indicating whether the query for the shown item's keyframes has answered, so an empty strip isn't
    /// announced while it loads.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool IsLoaded { get; private set; }

    /// <summary>
    /// Gets or sets a value indicating whether the item can't play in the app, so choosing only selects a moment and
    /// "Open in player" is offered (D026). Set by the panel.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpenPlayer), nameof(ShowsOpenInPlayer), nameof(UnavailableNote))]
    public partial bool IsFallback { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the file can be opened: it's there. Set by the panel.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpenPlayer), nameof(ShowsOpenInPlayer), nameof(UnavailableNote))]
    public partial bool IsFileAvailable { get; set; }

    /// <summary>
    /// Gets or sets why the file can't be opened, e.g. "The folder E:\Photos is offline. Connect drive 'Backup-2TB' to
    /// open these moments in a player." (MFC-1007); <see langword="null"/> while it's there. Set by the panel.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnavailableNote))]
    public partial string? UnavailableReason { get; set; }

    /// <summary>
    /// Gets a value indicating whether "Open in player" shows.
    /// </summary>
    public bool CanOpenPlayer => IsVisible && IsFallback && IsFileAvailable;

    /// <summary>
    /// Gets or sets a value indicating whether the match bar offers "Open in player" (D887), so the strip doesn't show
    /// a second one. Set by the panel.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsOpenInPlayer))]
    public partial bool HasMatchBar { get; set; }

    /// <summary>
    /// Gets a value indicating whether the strip's own "Open in player" button shows.
    /// </summary>
    public bool ShowsOpenInPlayer => CanOpenPlayer && !HasMatchBar;

    /// <summary>
    /// Gets the time of the keyframe that matched the search best (E09-S06-T03), or <see langword="null"/>.
    /// </summary>
    public TimeSpan? BestMoment { get; private set; }

    /// <summary>
    /// Gets what shows in place of "Open in player" while the file is offline or missing: the keyframes stay
    /// selectable for their time (DNEW-6), and this says why they can't be opened. <see langword="null"/> otherwise.
    /// </summary>
    public string? UnavailableNote => IsVisible && IsFallback && !IsFileAvailable ? UnavailableReason : null;

    /// <summary>
    /// Gets the chosen moment, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MomentText))]
    public partial TimeSpan? Moment { get; private set; }

    /// <summary>
    /// Gets the moment the user chose, or <see langword="null"/>: unlike <see cref="Moment"/>, not the best match the
    /// strip selected by itself.
    /// </summary>
    public TimeSpan? ChosenMoment { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the chosen time is on the clipboard.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MomentText))]
    public partial bool IsMomentCopied { get; private set; }

    /// <summary>
    /// Gets what the preview says about the chosen moment, e.g. "Selected moment: 02:37", then that it was copied;
    /// <see langword="null"/> without one. Only the fallback shows it: in-app playback jumps there instead.
    /// </summary>
    public string? MomentText => !IsFallback ? null
        : IsMomentCopied && CopiedMoment is { } copied ? localizer.Format("Keyframes_MomentCopied", Format.Timestamp(copied))
        : Moment is { } moment ? localizer.Format("Keyframes_MomentSelected", Format.Timestamp(moment))
        : null;

    // A search match can be copied without a chosen keyframe.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MomentText))]
    private partial TimeSpan? CopiedMoment { get; set; }

    /// <summary>
    /// Shows an item's strip: for a video or an animated image the keyframes load; for anything else it hides. The
    /// keyframe at <paramref name="bestMoment"/> is selected and tagged "Best match" once it loads, without seeking or
    /// copying anything (D886, D887).
    /// </summary>
    /// <param name="item">The item, or <see langword="null"/> for none.</param>
    /// <param name="bestMoment">The time of the keyframe that matched the search best, or <see langword="null"/>.</param>
    public void Show(ItemDetails? item, TimeSpan? bestMoment = null)
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
        ++loads;
        Clear();
        IsLoaded = false;
        Moment = null;
        ChosenMoment = null;
        IsMomentCopied = false;
        IsVisible = item is { MediaType: MediaType.Video or MediaType.AnimatedImage };
        shown = IsVisible ? item : null;
        BestMoment = IsVisible ? bestMoment : null;
        if (!IsVisible || sender is null)
        {
            return;
        }

        loading = new CancellationTokenSource();
        _ = LoadAsync(item!, loads, loading.Token, reload: false);
    }

    /// <summary>
    /// Loads the shown item's keyframes and pictures again, when its analysis ran (D370): the strip had nothing, or had
    /// the frames of an earlier run. The chosen moment stays when a keyframe still has its time; nothing flickers, since
    /// the old strip stays until the new one is ready.
    /// </summary>
    /// <param name="itemIds">The items whose analysis ran.</param>
    public void Reload(IReadOnlyCollection<Id<MediaItem>> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);

        if (shown is not { } item || !IsVisible || sender is null || !itemIds.Contains(item.Id))
        {
            return;
        }

        loading?.Cancel();
        loading?.Dispose();
        ++loads;
        loading = new CancellationTokenSource();
        _ = LoadAsync(item, loads, loading.Token, reload: true);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
        shown = null;
        Clear();
    }

    /// <summary>
    /// Chooses a moment, as clicking its keyframe does.
    /// </summary>
    /// <param name="keyframe">The keyframe.</param>
    [RelayCommand]
    public void Choose(KeyframeViewModel keyframe)
    {
        ArgumentNullException.ThrowIfNull(keyframe);

        foreach (var other in Keyframes)
        {
            other.IsSelected = ReferenceEquals(other, keyframe);
        }

        IsMomentCopied = false;
        Moment = keyframe.Timestamp;
        ChosenMoment = keyframe.Timestamp;
        Chosen?.Invoke(this, keyframe.Timestamp);
    }

    /// <summary>
    /// Opens the file in the default app, and copies the chosen time to the clipboard when there is one (D026).
    /// </summary>
    /// <returns>A task that completes when the time is copied.</returns>
    [RelayCommand(CanExecute = nameof(CanOpenPlayer))]
    public async Task OpenInPlayerAsync()
    {
        if (OpenExternal is { } external && await external())
        {
            return;
        }

        var selected = Moment;
        var opening = MomentToOpen?.Invoke() ?? selected;
        OpenPlayer?.Invoke();
        if (opening is { } moment && clipboard is not null)
        {
            try
            {
                await clipboard.SetTextAsync(Format.Timestamp(moment));
                CopiedMoment = moment;

                // Not when another frame was chosen while the clipboard was busy.
                IsMomentCopied = Moment == selected;
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                // No clipboard (e.g. no window): the time still shows.
                LogCopyFailed(logger, ex);
            }
        }
    }

    /// <summary>
    /// Loads a keyframe's picture as the strip gets to it. A long video has more than a thousand keyframes, so only the
    /// ones on screen hold a picture.
    /// </summary>
    /// <param name="keyframe">The keyframe that got a container.</param>
    /// <returns>A task that completes when the picture is there, or isn't wanted any more.</returns>
    public async Task ShowPictureAsync(KeyframeViewModel keyframe)
    {
        ArgumentNullException.ThrowIfNull(keyframe);

        if (!onScreen.Add(keyframe) || keyframe.Picture is not null || shown is not { } item || loading is not { } source)
        {
            return;
        }

        try
        {
            var lease = await LoadPictureAsync(item.Id, keyframe, source.Token);
            if (onScreen.Contains(keyframe) && keyframe.Picture is null)
            {
                keyframe.SetPicture(lease);
            }
            else
            {
                // Scrolled away meanwhile.
                lease?.Dispose();
            }
        }
        catch (OperationCanceledException)
        {
            // Another item took over.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The frame shows its time only.
            LogLoadFailed(logger, ex);
        }
    }

    /// <summary>
    /// Releases a keyframe's picture: the strip scrolled past it.
    /// </summary>
    /// <param name="keyframe">The keyframe that lost its container.</param>
    public void HidePicture(KeyframeViewModel keyframe)
    {
        ArgumentNullException.ThrowIfNull(keyframe);

        onScreen.Remove(keyframe);
        keyframe.SetPicture(null);
    }

    private async Task<ThumbnailLease?> LoadPictureAsync(Id<MediaItem> itemId, KeyframeViewModel keyframe, CancellationToken token) =>
        pictures is null ? null : await pictures.LoadAsync(itemId, keyframe.Index, token);

    partial void OnIsVisibleChanged(bool value) => OpenInPlayerCommand.NotifyCanExecuteChanged();

    partial void OnIsFallbackChanged(bool value)
    {
        OnPropertyChanged(nameof(MomentText));
        OpenInPlayerCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsFileAvailableChanged(bool value) => OpenInPlayerCommand.NotifyCanExecuteChanged();

    private async Task LoadAsync(ItemDetails item, int load, CancellationToken token, bool reload)
    {
        List<KeyframeViewModel>? pending = null;
        try
        {
            var markers = await sender!.Send(new GetItemKeyframesQuery(item.Id), token);
            if (load != loads)
            {
                return;
            }

            var keyframes = markers.Select(marker => new KeyframeViewModel(marker, localizer)).ToList();
            MarkBest(keyframes);
            if (!reload)
            {
                HasBestMatch = keyframes.Exists(keyframe => keyframe.IsBestMatch);
                Keyframes = keyframes;
                IsLoaded = true;
                if (shown?.MediaType == MediaType.Video && keyframes.Find(keyframe => keyframe.IsBestMatch) is { } best)
                {
                    // Pre-selected, as if chosen, but without seeking: the panel already opened the video there.
                    best.IsSelected = true;
                    Moment = best.Timestamp;
                }

                return;
            }

            // The new strip is made ready aside, then swapped in, so the shown one doesn't blink: the frames on screen
            // get their pictures first.
            pending = keyframes;
            var ready = keyframes.ToDictionary(frame => frame.Index);
            var tried = new HashSet<int>();
            while (onScreen.Select(frame => frame.Index).Where(index => ready.ContainsKey(index) && !tried.Contains(index)).Cast<int?>().FirstOrDefault() is { } next)
            {
                // Asked again after each one: the strip can be scrolled meanwhile.
                tried.Add(next);
                var keyframe = ready[next];
                var lease = await LoadPictureAsync(item.Id, keyframe, token);
                if (load != loads)
                {
                    lease?.Dispose();
                    return;
                }

                keyframe.SetPicture(lease);
            }

            var visible = onScreen.Select(frame => frame.Index).ToHashSet();
            foreach (var index in tried.Where(index => !visible.Contains(index)))
            {
                ready[index].SetPicture(null);
            }

            Swap(keyframes);
            pending = null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Another item took over.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The strip stays empty or without pictures; the preview works without it.
            LogLoadFailed(logger, ex);

            // The old strip stays after a failed reload, which cancelled the pictures it was still loading.
            if (reload && load == loads)
            {
                foreach (var keyframe in onScreen.Where(frame => frame.Picture is null).ToList())
                {
                    onScreen.Remove(keyframe);
                    _ = ShowPictureAsync(keyframe);
                }
            }
        }
        finally
        {
            // A reload that was cancelled or failed before the swap.
            if (pending is not null)
            {
                foreach (var keyframe in pending)
                {
                    keyframe.Dispose();
                }
            }
        }
    }

    // Replaces the strip with a reloaded one. The chosen moment stays on the keyframe that has its time; if none has,
    // the moment is dropped, as it points at a frame that is gone.
    private void Swap(List<KeyframeViewModel> keyframes)
    {
        var old = Keyframes;
        if (Moment is { } moment)
        {
            var chosen = keyframes.Find(keyframe => keyframe.Timestamp == moment);
            if (chosen is null)
            {
                Moment = null;
                ChosenMoment = null;
                IsMomentCopied = false;
            }
            else
            {
                chosen.IsSelected = true;
            }
        }

        onScreen.Clear();
        HasBestMatch = keyframes.Exists(keyframe => keyframe.IsBestMatch);
        Keyframes = keyframes;
        IsLoaded = true;
        foreach (var keyframe in old)
        {
            keyframe.Dispose();
        }
    }

    /// <summary>
    /// Follows a new best match for the item already shown (the results changed, the selection didn't): the tag moves,
    /// and nothing is selected, sought or copied.
    /// </summary>
    /// <param name="bestMoment">The time of the keyframe that matched best, or <see langword="null"/> for none.</param>
    public void ShowBest(TimeSpan? bestMoment)
    {
        if (!IsVisible)
        {
            return;
        }

        BestMoment = bestMoment;
        foreach (var keyframe in Keyframes)
        {
            var isBest = bestMoment == keyframe.Timestamp;
            if (keyframe.IsBestMatch && !isBest && keyframe.IsSelected && Moment == keyframe.Timestamp)
            {
                // It was selected only as the best match: the search is gone, so the choice goes with it.
                keyframe.IsSelected = false;
                Moment = null;
                ChosenMoment = null;
            }

            keyframe.IsBestMatch = isBest;
        }

        HasBestMatch = Keyframes.Any(keyframe => keyframe.IsBestMatch);
    }

    private void MarkBest(List<KeyframeViewModel> keyframes)
    {
        if (BestMoment is { } best && keyframes.Find(keyframe => keyframe.Timestamp == best) is { } match)
        {
            match.IsBestMatch = true;
        }
    }

    private void Clear()
    {
        var old = Keyframes;
        onScreen.Clear();
        HasBestMatch = false;
        Keyframes = [];
        foreach (var keyframe in old)
        {
            keyframe.Dispose();
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't load the keyframe strip")]
    private static partial void LogLoadFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't copy the chosen moment to the clipboard")]
    private static partial void LogCopyFailed(ILogger logger, Exception exception);
}

/// <summary>
/// One frame of the keyframe strip.
/// </summary>
public sealed partial class KeyframeViewModel : ViewModelBase, IDisposable
{
    private readonly Localizer localizer;
    private ThumbnailLease? lease;

    /// <summary>
    /// Initializes a new instance of the <see cref="KeyframeViewModel"/> class.
    /// </summary>
    /// <param name="marker">The keyframe.</param>
    /// <param name="localizer">UI strings.</param>
    public KeyframeViewModel(KeyframeMarker marker, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(marker);

        Marker = marker;
        this.localizer = localizer;
    }

    /// <summary>
    /// Gets the keyframe.
    /// </summary>
    public KeyframeMarker Marker { get; }

    /// <summary>
    /// Gets the keyframe's index among the item's keyframes.
    /// </summary>
    public int Index => Marker.Index;

    /// <summary>
    /// Gets where the keyframe is in the video.
    /// </summary>
    public TimeSpan Timestamp => Marker.Timestamp;

    /// <summary>
    /// Gets the time to show under the picture, e.g. <c>02:37</c>.
    /// </summary>
    public string TimeText => Format.Timestamp(Timestamp);

    /// <summary>
    /// Gets the keyframe's name for screen readers, e.g. "Keyframe at 02:37".
    /// </summary>
    public string Name => IsBestMatch ? localizer.Format("Match_BestFrameName", TimeText) : localizer.Format("Keyframes_Frame", TimeText);

    /// <summary>
    /// Gets or sets a value indicating whether this keyframe matched the search best (E09-S06-T03): it's tagged
    /// "Best match".
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name))]
    public partial bool IsBestMatch { get; set; }

    /// <summary>
    /// Gets the keyframe's picture, or <see langword="null"/> when there is none.
    /// </summary>
    [ObservableProperty]
    public partial Bitmap? Picture { get; private set; }

    /// <summary>
    /// Gets or sets a value indicating whether this is the chosen moment.
    /// </summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>
    /// Gives the keyframe its picture.
    /// </summary>
    /// <param name="newLease">The lease on the picture, or <see langword="null"/>.</param>
    public void SetPicture(ThumbnailLease? newLease)
    {
        lease?.Dispose();
        lease = newLease;
        Picture = newLease?.Bitmap;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Picture = null;
        lease?.Dispose();
        lease = null;
    }
}
