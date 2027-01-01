using System.ComponentModel;
using Avalonia;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Images;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Playback;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Viewer;
using MediaFileClassifier.Ui.ViewModels.Details;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.ItemDetails;
using MediaFileClassifier.UseCases.Browsing.ItemLocation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PreviewSource = MediaFileClassifier.Ui.Details.PreviewKind;
using TechnicalRowBuilder = MediaFileClassifier.Ui.Details.TechnicalRows;

namespace MediaFileClassifier.Ui.ViewModels.Viewer;

/// <summary>
/// The full-screen viewer (E14-S08): one item over the whole window, a picture, a video or an animation, shown with the
/// details panel's parts. While it's open the details panel lets its player go, so only one runs. Use it on the UI
/// thread.
/// </summary>
public sealed partial class ViewerViewModel : ViewModelBase, IDisposable
{
    /// <summary>
    /// The largest video frame the viewer decodes to, whatever the screen: 1080p.
    /// </summary>
    internal const int MaxVideoLongSide = 1920;

    /// <summary>
    /// The shorter side that goes with <see cref="MaxVideoLongSide"/>.
    /// </summary>
    internal const int MaxVideoShortSide = 1080;

    /// <summary>
    /// How long "First item" and "Last item" stay.
    /// </summary>
    internal static readonly TimeSpan NoticeTime = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan SkipStep = TimeSpan.FromSeconds(5);

    private readonly ISender sender;
    private readonly PreviewLoader previews;
    private readonly ShellRegions regions;
    private readonly ISettingsService settings;
    private readonly DetailsPanelViewModel details;
    private readonly Action focusBrowser;
    private readonly Localizer localizer;
    private readonly TimeProvider clock;
    private readonly ILogger logger;
    private readonly UnsavedChangesGuard? guard;
    private readonly IResultAnnotations? annotations;
    private readonly IEjectNotifications? ejects;
    private readonly VideoPlayerLauncher? player;
    private readonly IPlatformServices? platform;
    private readonly IAnimationSettings? animations;
    private readonly SelectionModel? selection;
    private readonly Func<IMediaResultSource>? results;
    private readonly Func<Id<MediaItem>, bool, Task>? reveal;
    private readonly ViewerPreloader ahead;
    private ViewerSequence? sequence;
    private CancellationTokenSource? session;
    private CancellationTokenSource? noticing;
    private Id<MediaItem> openedId;
    private int moves;
    private CancellationTokenSource? loading;
    private PreviewImage? preview;
    private IEjectRegistration? ejectRegistration;
    private bool loadingFullResolution;
    private bool isOpening;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="ViewerViewModel"/> class.
    /// </summary>
    /// <param name="sender">Sends the details query.</param>
    /// <param name="previews">Loads pictures and animations.</param>
    /// <param name="regions">The viewer is a region of the window while open.</param>
    /// <param name="settings">Remembers full screen or app window.</param>
    /// <param name="details">The details panel, which lets its player go while the viewer is open.</param>
    /// <param name="focusBrowser">Gives the grid the focus back.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="video">The viewer's own video player, or <see langword="null"/> without in-app playback.</param>
    /// <param name="clock">Times the delay before the original loads.</param>
    /// <param name="guard">Asks about unsaved edits before opening.</param>
    /// <param name="annotations">The search matches: a video opens at its matched moment (D886).</param>
    /// <param name="ejects">Lets a drive be ejected while its video is open.</param>
    /// <param name="logger">Logs files that couldn't be shown.</param>
    /// <param name="selection">The selection, which can narrow what the viewer goes through.</param>
    /// <param name="results">The results to go through; without them only the opened item shows.</param>
    /// <param name="reveal">Focuses an item in the browser on leaving; the flag keeps the selection.</param>
    /// <param name="platform">Opens a file in its default app.</param>
    /// <param name="animations">Windows' animation setting; without one animations count as on.</param>
    /// <param name="player">"Open in player" (E14-S10), or <see langword="null"/>.</param>
    public ViewerViewModel(
        ISender sender,
        PreviewLoader previews,
        ShellRegions regions,
        ISettingsService settings,
        DetailsPanelViewModel details,
        Action focusBrowser,
        Localizer localizer,
        VideoPlayerViewModel? video = null,
        TimeProvider? clock = null,
        UnsavedChangesGuard? guard = null,
        IResultAnnotations? annotations = null,
        IEjectNotifications? ejects = null,
        ILogger<ViewerViewModel>? logger = null,
        SelectionModel? selection = null,
        Func<IMediaResultSource>? results = null,
        Func<Id<MediaItem>, bool, Task>? reveal = null,
        IPlatformServices? platform = null,
        IAnimationSettings? animations = null,
        VideoPlayerLauncher? player = null)
    {
        this.player = player;
        this.platform = platform;
        this.animations = animations;
        this.selection = selection;
        this.results = results;
        this.reveal = reveal;
        this.sender = sender;
        this.previews = previews;
        this.regions = regions;
        this.settings = settings;
        this.details = details;
        this.focusBrowser = focusBrowser;
        this.localizer = localizer;
        this.clock = clock ?? TimeProvider.System;
        this.guard = guard;
        this.annotations = annotations;
        this.ejects = ejects;
        this.logger = logger ?? NullLogger<ViewerViewModel>.Instance;
        Video = video;
        if (video is not null)
        {
            video.PropertyChanged += OnVideoChanged;
        }
        ahead = new ViewerPreloader((id, token) => sender.Send(new GetItemDetailsQuery(id), token)!, previews, this.logger);
        regions.PropertyChanged += OnRegionsChanged;
    }

    /// <summary>
    /// Gets a value indicating whether a slideshow fades each item in: not while Windows' animation effects are off
    /// (E14-S09).
    /// </summary>
    public bool Fades => animations?.AreAnimationsEnabled != false;

    /// <summary>
    /// Gets the video player, or <see langword="null"/> without in-app playback.
    /// </summary>
    public VideoPlayerViewModel? Video { get; }

    /// <summary>
    /// Gets a value indicating whether the viewer is shown.
    /// </summary>
    public bool IsOpen => ReferenceEquals(regions.Viewer, this);

    /// <summary>
    /// Gets the shown item.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PictureName), nameof(PictureHelp), nameof(FileName), nameof(ShowsFileName), nameof(CanZoom))]
    [NotifyPropertyChangedFor(nameof(CanOpenInPlayer), nameof(PlayerMenuText))]
    public partial ItemDetails? Item { get; private set; }

    /// <summary>
    /// Gets the picture: the thumbnail at first, then the original.
    /// </summary>
    [ObservableProperty]
    public partial Bitmap? PreviewBitmap { get; private set; }

    /// <summary>
    /// Gets the orientation to draw <see cref="PreviewBitmap"/> with.
    /// </summary>
    [ObservableProperty]
    public partial ImageOrientation PreviewOrientation { get; private set; } = ImageOrientation.Normal;

    /// <summary>
    /// Gets the original's size as shown, which zooming counts in.
    /// </summary>
    [ObservableProperty]
    public partial Size PreviewImageSize { get; private set; }

    /// <summary>
    /// Gets the animated GIF or WebP, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanZoom))]
    public partial AnimatedPreviewViewModel? Animation { get; private set; }

    /// <summary>
    /// Gets "24 of 1,204", or "3 of 12 selected"; empty until the results are read.
    /// </summary>
    [ObservableProperty]
    public partial string CounterText { get; private set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether there's more than one item to go through.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviousCommand), nameof(NextCommand))]
    public partial bool CanNavigate { get; private set; }

    /// <summary>
    /// Gets "First item" or "Last item" shortly after an arrow that can't go on, or else <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? Notice { get; private set; }

    /// <summary>
    /// Gets the accessible name of the picture: the title, or the file name.
    /// </summary>
    public string PictureName => string.IsNullOrWhiteSpace(Item?.Title) ? Item?.FileName ?? string.Empty : Item.Title;

    /// <summary>
    /// Gets the file name under the title.
    /// </summary>
    public string FileName => Item?.FileName ?? string.Empty;

    /// <summary>
    /// Gets the description, read after <see cref="PictureName"/>.
    /// </summary>
    public string PictureHelp => Item?.Description ?? string.Empty;

    /// <summary>
    /// Gets or sets the screen's size in pixels, which the view sets: originals and video frames are scaled to it.
    /// </summary>
    internal PixelSize ScreenPixels { get; set; } = new(MaxVideoLongSide, MaxVideoShortSide);

    /// <summary>
    /// Gets a task for the latest load, for tests.
    /// </summary>
    internal Task Loading { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Gets a task for reading the result order, for tests.
    /// </summary>
    internal Task Sequencing { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Gets a task for going back to the browser after leaving, for tests.
    /// </summary>
    internal Task Returning { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Gets what is loaded ahead, for tests.
    /// </summary>
    internal ViewerPreloader Ahead => ahead;

    private int LongestEdge => Math.Max(ScreenPixels.Width, ScreenPixels.Height);

    /// <summary>
    /// The largest video frame on a screen: the screen's size, up to 1080p in the screen's orientation.
    /// </summary>
    /// <param name="screen">The screen's size in pixels.</param>
    /// <returns>The frame limit.</returns>
    internal static PixelSize VideoLimit(PixelSize screen)
    {
        var landscape = screen.Width >= screen.Height;
        return new PixelSize(
            Math.Min(screen.Width, landscape ? MaxVideoLongSide : MaxVideoShortSide),
            Math.Min(screen.Height, landscape ? MaxVideoShortSide : MaxVideoLongSide));
    }

    /// <summary>
    /// Shows an item, after asking about unsaved edits. Does nothing while the viewer is already open.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <returns><see langword="true"/> if it opened.</returns>
    public async Task<bool> OpenAsync(Id<MediaItem> itemId)
    {
        if (disposed || IsOpen || isOpening)
        {
            return false;
        }

        // A second double-click while the question or the query is out must not open a second time.
        isOpening = true;
        try
        {
            if (guard is not null && !await guard.ConfirmLeaveAsync())
            {
                return false;
            }

            var item = await sender.Send(new GetItemDetailsQuery(itemId));
            if (item is null || disposed)
            {
                return false;
            }

            // F11 or the menu with several selected and the focus elsewhere: only the selected ones are shown.
            ViewerSequence? picked = null;
            if (selection is { Count: > 1 } && !selection.IsSelected(itemId))
            {
                picked = await LoadSequenceAsync(itemId, CancellationToken.None);
                if (picked is not null)
                {
                    item = await sender.Send(new GetItemDetailsQuery(picked.Current)) ?? item;
                }
            }

            if (disposed)
            {
                return false;
            }

            Show(item);
            session = new CancellationTokenSource();
            Sequencing = ReadSequenceAsync(picked, session.Token);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogLoadFailed(logger, ex);
            return false;
        }
        finally
        {
            isOpening = false;
        }
    }

    /// <summary>
    /// Leaves the viewer: the window is as it was, and the grid has the focus.
    /// </summary>
    [RelayCommand]
    public void Close() => Close(returnToBrowser: true);

    /// <summary>
    /// Shows the item before this one in the results.
    /// </summary>
    /// <returns>A task that completes when the item changed.</returns>
    [RelayCommand(CanExecute = nameof(CanNavigate), AllowConcurrentExecutions = true)]
    public Task PreviousAsync() => GoToAsync(Wrapped((sequence?.Index ?? 0) - 1));

    /// <summary>
    /// Shows the next item in the results.
    /// </summary>
    /// <returns>A task that completes when the item changed.</returns>
    [RelayCommand(CanExecute = nameof(CanNavigate), AllowConcurrentExecutions = true)]
    public Task NextAsync() => GoToAsync(Wrapped((sequence?.Index ?? 0) + 1));

    /// <summary>
    /// Shows the first item.
    /// </summary>
    /// <returns>A task that completes when the item changed.</returns>
    public Task FirstAsync() => sequence is { Index: > 0 } ? GoToAsync(0) : Task.CompletedTask;

    /// <summary>
    /// Shows the last item.
    /// </summary>
    /// <returns>A task that completes when the item changed.</returns>
    public Task LastAsync() => sequence is { } items && items.Index < items.Count - 1 ? GoToAsync(items.Count - 1) : Task.CompletedTask;

    private void Close(bool returnToBrowser, bool showItem = false)
    {
        if (!IsOpen)
        {
            return;
        }

        StopSlideshow();
        var last = Item?.Id;
        var moved = returnToBrowser && last is { } shown && (showItem || shown != openedId);
        var picked = !showItem && (sequence?.IsPicked ?? false);
        EndSession();
        StopHiding();
        StopListeningForEject();
        ReleaseMedia();
        SetPreview(null);
        PreviewImageSize = default;
        if (Video is not null && details.Video is { } shared)
        {
            shared.Volume = Video.Volume;
            shared.IsMuted = Video.IsMuted;
        }

        Item = null;
        regions.IsViewerFullScreen = false;
        regions.Viewer = null;
        ReleaseScreenHold();
        if (moved && reveal is not null)
        {
            Returning = ReturnAsync(last!.Value, picked);
        }
        else
        {
            details.Resume();
            focusBrowser();
        }
    }

    /// <summary>
    /// Switches between the whole screen and the app window, and remembers the choice.
    /// </summary>
    [RelayCommand]
    public void ToggleFullScreen()
    {
        if (!IsOpen)
        {
            return;
        }

        var fullScreen = !regions.IsViewerFullScreen;
        regions.IsViewerFullScreen = fullScreen;
        settings.Update(current => current with { ViewerInWindow = !fullScreen });
    }

    /// <summary>
    /// Plays or pauses the video or animation.
    /// </summary>
    public void TogglePlay()
    {
        if (IsSlideshow)
        {
            ToggleSlideshowPause();
        }
        else if (Animation is { } animation)
        {
            animation.TogglePlay();
        }
        else if (Video is { IsActive: true } video && video.TogglePlayCommand.CanExecute(null))
        {
            video.TogglePlayCommand.Execute(null);
        }
    }

    /// <summary>
    /// Mutes or unmutes.
    /// </summary>
    public void ToggleMute()
    {
        if (Video is { IsActive: true } video)
        {
            video.IsMuted = !video.IsMuted;
        }
    }

    /// <summary>
    /// Steps a frame of the animated image (D421).
    /// </summary>
    /// <param name="forward">The next frame, rather than the previous.</param>
    public void StepFrame(bool forward)
    {
        if (forward)
        {
            Animation?.StepForward();
        }
        else
        {
            Animation?.StepBack();
        }
    }

    /// <summary>
    /// Jumps 5 seconds in the video.
    /// </summary>
    /// <param name="forward">Forward, rather than back.</param>
    public void Skip(bool forward)
    {
        if (Video is not { IsActive: true, FailureText: null } video)
        {
            return;
        }

        var time = video.Position + (forward ? SkipStep : -SkipStep);
        if (time > video.Duration && video.Duration > TimeSpan.Zero)
        {
            time = video.Duration;
        }

        video.JumpTo(time < TimeSpan.Zero ? TimeSpan.Zero : time);
    }

    /// <summary>
    /// Loads the full resolution once the zoom needs more pixels than the screen-sized picture has (D203).
    /// </summary>
    /// <param name="zoom">Screen pixels per original pixel.</param>
    /// <returns>A task that completes when the picture is up to date.</returns>
    public Task OnZoomChangedAsync(double zoom)
    {
        if (preview is not { Kind: PreviewSource.ScreenSized } shown || loadingFullResolution || Item is not { } item)
        {
            return Task.CompletedTask;
        }

        var needed = Math.Max(shown.SourceSize.Width, shown.SourceSize.Height) * zoom;
        var available = Math.Max(shown.Size.Width, shown.Size.Height);
        return needed > available ? LoadFullResolutionAsync(item) : Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        regions.PropertyChanged -= OnRegionsChanged;
        StopStep();
        EndSession();
        StopHiding();
        StopListeningForEject();
        ReleaseMedia();
        SetPreview(null);
        ReleaseScreenHold();
        if (Video is not null)
        {
            Video.PropertyChanged -= OnVideoChanged;
            Video.Dispose();
        }
    }

    private void Show(ItemDetails item)
    {
        details.Suspend();
        if (Video is not null && details.Video is { } shared)
        {
            Video.Volume = shared.Volume;
            Video.IsMuted = shared.IsMuted;
        }

        openedId = item.Id;
        SetItem(item);
        regions.Viewer = this;
        regions.IsViewerFullScreen = !settings.Current.ViewerInWindow;
        IsMetadataOpen = settings.Current.ViewerMetadata;
        ReadInterval();
        HoldControls = false;
        ShowControls();
        ListenForEject(item);
        Loading = LoadAsync(item);
    }

    private void SetItem(ItemDetails item)
    {
        PreviewImageSize = TechnicalRowBuilder.ShownSize(item.Technical) is { } size ? new Size(size.Width, size.Height) : default;
        Item = item;
        _ = ReadExtrasAsync(item);
    }

    private void ChangeItem(ItemDetails item)
    {
        StopListeningForEject();
        ReleaseMedia();
        SetPreview(null);
        SetItem(item);
        ListenForEject(item);
        Loading = LoadAsync(item);
    }

    private async Task<ViewerSequence?> LoadSequenceAsync(Id<MediaItem> start, CancellationToken token) =>
        selection is not null && results is not null
            ? await ViewerSequence.LoadAsync(results(), selection, start, token)
            : null;

    private async Task ReadSequenceAsync(ViewerSequence? loaded, CancellationToken token)
    {
        try
        {
            loaded ??= await LoadSequenceAsync(openedId, token);
            if (token.IsCancellationRequested || loaded is null)
            {
                return;
            }

            sequence = loaded;
            UpdatePosition();
            Announce();
            if (Loading.IsCompleted)
            {
                LoadAhead();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The viewer closed.
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The item still shows; only moving on isn't possible.
            LogLoadFailed(logger, ex);
        }
    }

    // The position and counter change at once, so held arrow keys move on while items are still being read; only
    // the last one asked for is shown.
    private async Task GoToAsync(int index, bool fromSlideshow = false)
    {
        if (!IsOpen || sequence is not { } items || session is not { Token: var token })
        {
            return;
        }

        if (index < 0 || index >= items.Count)
        {
            ShowNotice(index < 0 ? "Viewer_FirstItem" : "Viewer_LastItem");
            return;
        }

        // By hand, the slideshow's time starts over with the item asked for.
        StopStep();
        if (!fromSlideshow)
        {
            failures = 0;
        }

        var back = !fromSlideshow && index < items.Index;
        items.Index = index;
        var move = ++moves;
        ClearNotice();
        UpdatePosition();

        // Loads that no longer matter stop before the new item's starts.
        ahead.Keep([items.Current, .. items.Neighbours(IsSlideshow)]);
        try
        {
            while (true)
            {
                var id = items.Current;
                var item = await sender.Send(new GetItemDetailsQuery(id), token);
                if (move != moves || token.IsCancellationRequested)
                {
                    return;
                }

                if (item is not null)
                {
                    if (Item?.Id != item.Id)
                    {
                        ChangeItem(item);
                        if (!IsSlideshow)
                        {
                            Announce();
                        }
                    }

                    ArmSlideshow();
                    return;
                }

                // Removed since the viewer opened: the next one takes its place.
                var removed = items.Index;
                items.RemoveCurrent();
                if (items.Count == 0)
                {
                    Close();
                    return;
                }

                if (back && removed > 0)
                {
                    items.Index = removed - 1;
                }

                UpdatePosition();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The viewer closed.
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogLoadFailed(logger, ex);
            StopSlideshow();
        }
    }

    // A slideshow starts over at the end, also by hand.
    private int Wrapped(int index) => IsSlideshow && sequence is { Count: > 0 } items ? (index + items.Count) % items.Count : index;

    private void UpdatePosition()
    {
        if (sequence is not { } items)
        {
            CounterText = string.Empty;
            CanNavigate = false;
            return;
        }

        CounterText = localizer.Format(items.IsPicked ? "Viewer_CounterSelected" : "Viewer_Counter", items.Index + 1, items.Count);
        CanNavigate = items.Count > 1;
    }

    private void Announce() => Announcement = CounterText.Length == 0
        ? PictureName
        : localizer.Format("Viewer_Announcement", PictureName, CounterText);

    private void ShowNotice(string key)
    {
        ClearNotice();
        var cancel = noticing = new CancellationTokenSource();
        Notice = localizer.Get(key);
        _ = ExpireNoticeAsync(cancel.Token);
    }

    private async Task ExpireNoticeAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(NoticeTime, clock, token);
            Notice = null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Another notice, another item or the viewer closed.
        }
    }

    private void ClearNotice()
    {
        noticing?.Cancel();
        noticing?.Dispose();
        noticing = null;
        Notice = null;
    }

    private void EndSession()
    {
        moves++;
        session?.Cancel();
        session?.Dispose();
        session = null;
        sequence = null;
        ahead.Clear();
        ClearNotice();
        UpdatePosition();
    }

    private async Task ReturnAsync(Id<MediaItem> last, bool keepSelection)
    {
        try
        {
            await reveal!(last, keepSelection);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRevealFailed(logger, ex);
        }
        finally
        {
            // The details panel prepares for the new selection, unless the viewer has opened again.
            if (!disposed && !IsOpen)
            {
                details.Resume();
                focusBrowser();
            }
        }
    }

    private async Task LoadAsync(ItemDetails item)
    {
        ReleaseMedia();
        SetProblem(
            item.Location.Availability switch
            {
                ItemAvailability.Available => null,
                ItemAvailability.Offline => "Viewer_FolderOffline",
                _ => "Viewer_FileMissing",
            });
        if (Video is { } video)
        {
            video.Show(item);
            if (video is { IsActive: true, FailureText: null } && annotations?.GetMatch(item.Id)?.BestMoment is { } moment)
            {
                video.ShowMatch(moment.Time);
                video.JumpTo(MatchBarViewModel.OpeningTime(moment.Time));
            }
        }

        var load = loading = new CancellationTokenSource();
        var token = load.Token;
        IsBusy = false;
        var spinning = CancellationTokenSource.CreateLinkedTokenSource(token);
        _ = ShowBusyAsync(spinning.Token);

        // Loaded ahead and not yet shown: whoever leaves without showing it disposes it.
        Task<PreviewImage?>? early = null;
        try
        {
            var canShowOriginal = PreviewLoader.CanShowOriginal(item);
            early = canShowOriginal ? ahead.Take(item, token) : null;
            if (!canShowOriginal)
            {
                // Only the thumbnail will show, so it fits and zooms in its own pixels.
                PreviewImageSize = default;
            }

            // With the picture already there, the thumbnail would only flash.
            if (early is not { IsCompletedSuccessfully: true, Result: not null })
            {
                var thumbnail = await previews.LoadThumbnailAsync(item, token);
                if (token.IsCancellationRequested)
                {
                    thumbnail?.Dispose();
                    return;
                }

                SetPreview(thumbnail);
            }

            if (!canShowOriginal)
            {
                return;
            }

            var loaded = false;
            if (early is null)
            {
                await Task.Delay(DetailsPanelViewModel.OriginalDelay, clock, token);
            }
            else if (await early is { } picture)
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }

                SetPreview(picture);
                early = null;
                loaded = true;
            }

            if (item.MediaType == MediaType.AnimatedImage && await TryPlayAnimationAsync(item, token))
            {
                return;
            }

            if (loaded)
            {
                return;
            }

            var original = await previews.LoadOriginalAsync(item, LongestEdge, token);
            if (token.IsCancellationRequested)
            {
                original.Dispose();
                return;
            }

            SetPreview(original);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The viewer closed.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ImageDecoderUnavailableException)
        {
            LogShowFailed(logger, item.FileName, ex);
            if (!token.IsCancellationRequested)
            {
                SetProblem("Viewer_CantShow", offersDefaultApp: true);
            }
        }
        finally
        {
            if (early is not null)
            {
                ViewerPreloader.Discard(early);
            }

            await spinning.CancelAsync();
            spinning.Dispose();
            if (ReferenceEquals(loading, load))
            {
                IsBusy = false;
                if (!token.IsCancellationRequested)
                {
                    LoadAhead();
                }
            }
        }
    }

    private void LoadAhead()
    {
        if (IsOpen && sequence is { Count: > 0 } items)
        {
            ahead.Load(items.Neighbours(IsSlideshow), LongestEdge);
        }
    }

    private async Task<bool> TryPlayAnimationAsync(ItemDetails item, CancellationToken token)
    {
        AnimatedImageLoad? loaded;
        try
        {
            loaded = await previews.LoadAnimationAsync(item, token);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            // A corrupt or unusual file must not stop the first frame from showing.
            LogShowFailed(logger, item.FileName, ex);
            return false;
        }

        if (token.IsCancellationRequested)
        {
            (loaded?.Animation as IDisposable)?.Dispose();
            return true;
        }

        if (loaded?.Animation is not { } animation)
        {
            // One frame, or too large to play (D422): show the first frame.
            if (loaded is { DecodedBytes: > 0 })
            {
                SetProblem("Details_Preview_Animation_TooLarge");
            }

            return false;
        }

        Animation = new AnimatedPreviewViewModel(animation, clock, localizer);
        if (IsSlideshowPaused)
        {
            Animation.Pause();
        }

        return true;
    }

    private async Task LoadFullResolutionAsync(ItemDetails item)
    {
        loadingFullResolution = true;
        var token = loading?.Token ?? default;
        try
        {
            var full = await previews.LoadOriginalAsync(item, maxLongestEdge: null, token);
            if (token.IsCancellationRequested || !ReferenceEquals(Item, item))
            {
                full.Dispose();
                return;
            }

            SetPreview(full);
        }
        catch (OperationCanceledException)
        {
            // The viewer closed.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            LogShowFailed(logger, item.FileName, ex);
        }
        finally
        {
            loadingFullResolution = false;
        }
    }

    // Stops loading and lets the player and animation go; the picture stays until it's replaced.
    private void ReleaseMedia()
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
        var animation = Animation;
        Animation = null;
        animation?.Dispose();
        Video?.Release();
    }

    private void SetPreview(PreviewImage? image)
    {
        var old = preview;
        preview = image;
        PreviewBitmap = image?.Bitmap;
        PreviewOrientation = image?.Orientation ?? ImageOrientation.Normal;
        if (image is { Kind: not PreviewSource.Thumbnail } && PreviewImageSize == default)
        {
            // Without extracted dimensions, the original's own size keeps zooming in true pixels.
            var source = image.SourceSize;
            PreviewImageSize = image.Orientation >= ImageOrientation.Transpose ? new Size(source.Height, source.Width) : new Size(source.Width, source.Height);
        }

        old?.Dispose();
    }

    private void ListenForEject(ItemDetails item)
    {
        if (ejects is null
            || item is not { MediaType: MediaType.Video or MediaType.AnimatedImage, Location.Availability: ItemAvailability.Available }
            || ejects.Register(item.Location.Location.Folder) is not { } registration)
        {
            return;
        }

        registration.EjectRequested += OnEjectRequested;
        registration.EjectCancelled += OnEjectCancelled;
        ejectRegistration = registration;
    }

    private void StopListeningForEject()
    {
        if (ejectRegistration is { } registration)
        {
            registration.EjectRequested -= OnEjectRequested;
            registration.EjectCancelled -= OnEjectCancelled;
            registration.Dispose();
        }

        ejectRegistration = null;
    }

    // Raised on the UI thread by the window's message hook: the file must be closed before it returns.
    private void OnEjectRequested(object? sender, EventArgs e)
    {
        PauseSlideshow();
        ReleaseMedia();
        ahead.Clear();
    }

    private void OnEjectCancelled(object? sender, EventArgs e)
    {
        if (!disposed && IsOpen && Item is { } item)
        {
            Loading = LoadAsync(item);
        }
    }

    // Something else took the browser's place, e.g. a notification opened the review queue: show it.
    private void OnRegionsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellRegions.IsViewerFullScreen))
        {
            OnPropertyChanged(nameof(SizeLabel));
        }

        if (e.PropertyName == nameof(ShellRegions.Browser))
        {
            Close(returnToBrowser: false);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't load the item for the full-screen viewer")]
    private static partial void LogLoadFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't show the last viewed item in the browser")]
    private static partial void LogRevealFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't show {FileName} in the full-screen viewer")]
    private static partial void LogShowFailed(ILogger logger, string fileName, Exception exception);
}
