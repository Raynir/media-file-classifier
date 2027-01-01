using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Browsing.ItemDetails;
using MediaFileClassifier.UseCases.Browsing.ItemLocation;
using MediaFileClassifier.UseCases.Collections.GetItemCollections;
using MediaFileClassifier.UseCases.Favorites.GetFavoriteState;
using MediaFileClassifier.UseCases.Favorites.ToggleFavorite;
using Microsoft.Extensions.Logging;
using TechnicalRowBuilder = MediaFileClassifier.Ui.Details.TechnicalRows;

namespace MediaFileClassifier.Ui.ViewModels.Viewer;

/// <summary>
/// What lies over the picture (MFC-487): the controls and their hiding, the metadata panel, the spinner, problems and
/// the item's own actions.
/// </summary>
public sealed partial class ViewerViewModel
{
    /// <summary>
    /// How long the controls stay without the pointer moving.
    /// </summary>
    internal static readonly TimeSpan ControlsTime = TimeSpan.FromSeconds(3);

    /// <summary>
    /// How long a load runs before the spinner shows.
    /// </summary>
    internal static readonly TimeSpan SpinnerDelay = TimeSpan.FromMilliseconds(500);

    private CancellationTokenSource? hiding;
    private int favoriteToggles;

    /// <summary>
    /// Raised to zoom or move the picture, which the view does.
    /// </summary>
    internal event EventHandler<ViewerZoom>? ZoomRequested;

    /// <summary>
    /// Gets a value indicating whether the bars and the pointer are shown.
    /// </summary>
    [ObservableProperty]
    public partial bool ControlsVisible { get; private set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the controls must stay: the pointer or the focus is on them, or a menu is open.
    /// </summary>
    internal bool HoldControls { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the metadata panel is open; remembered.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MetadataLabel))]
    public partial bool IsMetadataOpen { get; set; }

    /// <summary>
    /// Gets the metadata panel's rows; empty fields are left out.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<DetailRow> MetadataRows { get; private set; } = [];

    /// <summary>
    /// Gets a value indicating whether the item is a favorite.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FavoriteLabel))]
    public partial bool IsFavorite { get; private set; }

    /// <summary>
    /// Gets a value indicating whether a load is taking long.
    /// </summary>
    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    /// <summary>
    /// Gets why the item can't be shown, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string? Problem { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the default app is offered next to <see cref="Problem"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial bool OffersDefaultApp { get; private set; }

    /// <summary>
    /// Gets a value indicating whether there's something to say about the item.
    /// </summary>
    public bool HasProblem => Problem is not null || OffersDefaultApp;

    /// <summary>
    /// Gets the name of the button that switches between full screen and the app window.
    /// </summary>
    public string SizeLabel => localizer.Get(regions.IsViewerFullScreen ? "Viewer_FillWindow" : "Viewer_FullScreen");

    /// <summary>
    /// Gets a value indicating whether the file name says more than the name above it.
    /// </summary>
    public bool ShowsFileName => PictureName != FileName;

    /// <summary>
    /// Gets a value indicating whether there's a picture to zoom; a video fills the screen as it is.
    /// </summary>
    public bool CanZoom => Item?.MediaType != MediaType.Video && Animation is null;

    /// <summary>
    /// Gets "{title}, {n} of {total}", read out for each new item.
    /// </summary>
    [ObservableProperty]
    public partial string Announcement { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the panel toggle's name.
    /// </summary>
    public string MetadataLabel => localizer.Get(IsMetadataOpen ? "Viewer_HideMetadata" : "Viewer_ShowMetadata");

    /// <summary>
    /// Gets the favorite button's name.
    /// </summary>
    public string FavoriteLabel => localizer.Get(IsFavorite ? "Viewer_RemoveFavorite" : "Viewer_AddFavorite");

    /// <summary>
    /// Shows the controls and hides them again after <see cref="ControlsTime"/> without another call.
    /// </summary>
    public void ShowControls()
    {
        ControlsVisible = true;
        StopHiding();
        if (IsOpen)
        {
            var cancel = hiding = new CancellationTokenSource();
            _ = HideControlsAsync(cancel.Token);
        }
    }

    /// <summary>
    /// Zooms or moves the picture.
    /// </summary>
    /// <param name="zoom">What to do.</param>
    public void Zoom(ViewerZoom zoom)
    {
        if (CanZoom)
        {
            ZoomRequested?.Invoke(this, zoom);
        }
    }

    /// <summary>
    /// Opens or closes the metadata panel.
    /// </summary>
    [RelayCommand]
    public void ToggleMetadata()
    {
        IsMetadataOpen = !IsMetadataOpen;
        var open = IsMetadataOpen;
        settings.Update(current => current with { ViewerMetadata = open });
    }

    /// <summary>
    /// Marks or unmarks the item as a favorite.
    /// </summary>
    /// <returns>A task that completes when the mark changed.</returns>
    [RelayCommand]
    public async Task ToggleFavoriteAsync()
    {
        if (Item is not { } item)
        {
            return;
        }

        favoriteToggles++;
        try
        {
            if (await sender.Send(new ToggleFavoriteCommand([item.Id])) is { } marked && Item?.Id == item.Id)
            {
                IsFavorite = marked;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogActionFailed(logger, ex);
        }
    }

    /// <summary>
    /// Opens the file in its default app, leaving full screen but keeping the viewer.
    /// </summary>
    /// <returns>A task that completes when the app was asked to open it.</returns>
    [RelayCommand]
    public async Task OpenInDefaultAppAsync()
    {
        if (platform is null || Item is not { Location: { Availability: ItemAvailability.Available, Location: var location } })
        {
            return;
        }

        MakeWayForAnotherApp();
        try
        {
            await platform.OpenWithDefaultAppAsync(location);
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException)
        {
            LogActionFailed(logger, ex);
        }
    }

    /// <summary>
    /// Gets a value indicating whether the shown item can open in a player: an available video.
    /// </summary>
    public bool CanOpenInPlayer => player is not null
        && Item is { MediaType: MediaType.Video, Location.Availability: ItemAvailability.Available };

    /// <summary>
    /// Gets the More menu's text for it, which names a chosen player.
    /// </summary>
    public string? PlayerMenuText => player?.ButtonText;

    /// <summary>
    /// Reads the player entry again, as the More menu opens: the player or the language may have changed.
    /// </summary>
    public void RefreshPlayerMenu() => OnPropertyChanged(nameof(PlayerMenuText));

    /// <summary>
    /// Opens the shown video in the chosen player where playback is (E14-S10), and pauses here. Anything but a video does
    /// nothing.
    /// </summary>
    /// <returns>A task that completes when the program was asked to start.</returns>
    [RelayCommand]
    public async Task OpenInPlayerAsync()
    {
        if (player is null
            || Item is not { MediaType: MediaType.Video, Location: { Availability: ItemAvailability.Available, Location: var location } } item)
        {
            return;
        }

        var moment = Video is { IsActive: true, IsReady: true, FailureText: null } video
            ? (video.Position > TimeSpan.Zero ? video.Position : null)
            : details.PlayerMomentOf(item.Id);
        MakeWayForAnotherApp();
        await player.OpenAsync(location, moment);
    }

    /// <summary>
    /// Leaves the viewer with the item focused and selected in the browser.
    /// </summary>
    [RelayCommand]
    public void ShowInBrowser() => Close(returnToBrowser: true, showItem: true);

    // Another program takes the screen: leave full screen, and stop what plays here.
    private void MakeWayForAnotherApp()
    {
        if (regions.IsViewerFullScreen)
        {
            // Not remembered: the next opening is as the user left it with F11.
            regions.IsViewerFullScreen = false;
        }

        if (IsSlideshow)
        {
            PauseSlideshow();
        }
        else if (Video is { IsPlaying: true } || Animation is { IsPlaying: true })
        {
            TogglePlay();
        }
    }

    private void StopHiding()
    {
        hiding?.Cancel();
        hiding?.Dispose();
        hiding = null;
    }

    private async Task HideControlsAsync(CancellationToken token)
    {
        try
        {
            do
            {
                await Task.Delay(ControlsTime, clock, token);
            }
            while (HoldControls);

            ControlsVisible = false;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Moved again, or the viewer closed.
        }
    }

    private async Task ShowBusyAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(SpinnerDelay, clock, token);
            IsBusy = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Loaded in time, or another item.
        }
    }

    private void SetProblem(string? key, bool offersDefaultApp = false)
    {
        // An animation too large to play still shows its first frame.
        itemFailed = key is not null && key != "Details_Preview_Animation_TooLarge";
        Problem = key is null ? null : localizer.Get(key);
        OffersDefaultApp = offersDefaultApp;
    }

    // The player reports a failure on its own, after it was given the video.
    private void OnVideoChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Details.VideoPlayerViewModel.FailureText))
        {
            // Said here, with the default app next to it, instead of in the player.
            if (Video?.FailureText is { } failure && Item?.Location.Availability == ItemAvailability.Available)
            {
                Problem = failure;
                OffersDefaultApp = true;
                itemFailed = true;
                videoChanged?.TrySetResult();
            }
        }
        else if (e.PropertyName == nameof(Details.VideoPlayerViewModel.State))
        {
            OnVideoStateChanged();
        }
    }

    // Reads what the item itself doesn't carry. A newer item wins.
    private async Task ReadExtrasAsync(ItemDetails item)
    {
        MetadataRows = BuildRows(item, collections: null);
        IsFavorite = false;
        var toggles = favoriteToggles;
        try
        {
            var favorite = await sender.Send(new GetFavoriteStateQuery([item.Id]));
            var collections = await sender.Send(new GetItemCollectionsQuery([item.Id]));
            if (ReferenceEquals(Item, item))
            {
                // A mark made while this was read is newer than what was read.
                if (toggles == favoriteToggles)
                {
                    IsFavorite = favorite;
                }

                MetadataRows = BuildRows(item, string.Join(" · ", collections.Select(entry => entry.Collection.Name)));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogLoadFailed(logger, ex);
        }
    }

    private List<DetailRow> BuildRows(ItemDetails item, string? collections)
    {
        var culture = CultureInfo.CurrentCulture;
        var rows = new List<DetailRow>();
        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                rows.Add(new DetailRow(localizer.Get(key), value));
            }
        }

        Add("Details_Description", item.Description);
        Add("Details_Tags", string.Join(" · ", item.Tags));
        Add("Viewer_Collections", collections);
        Add("Viewer_Date", item.Technical is { } taken && TechnicalRowBuilder.DateTaken(taken, localizer) is { } date
            ? date
            : Format.DateTime(item.FileModifiedAt, culture));
        Add("Details_FileSize", $"{Format.FileSize(item.SizeBytes, culture)} · {item.FileFormat.ToUpperInvariant()}");
        Add("Details_Dimensions", TechnicalRowBuilder.ShownSize(item.Technical) is { } size
            ? localizer.Format("Viewer_Dimensions_Value", size.Width, size.Height)
            : null);
        return rows;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't do the full-screen viewer's action on the item")]
    private static partial void LogActionFailed(ILogger logger, Exception exception);
}
