using MediaFileClassifier.Ui.Tests.Shortcuts;
using MediaFileClassifier.Infrastructure.Abstractions.Frames;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Labs.AnimatedImage;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Transcripts;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Playback;
using MediaFileClassifier.Infrastructure.Abstractions.Previews;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.Media.Images;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Media;
using MediaFileClassifier.Testing.Platform;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Playback;
using MediaFileClassifier.Ui.Review;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.Ui.Tests.Playback;
using MediaFileClassifier.Ui.ViewModels.Details;
using MediaFileClassifier.Ui.Views.Details;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.ItemDetails;
using MediaFileClassifier.UseCases.Browsing.ItemKeyframes;
using MediaFileClassifier.UseCases.Browsing.Selection;
using MediaFileClassifier.UseCases.Transcripts.GetItemTranscript;
using MediaFileClassifier.UseCases.Browsing.ItemLocation;
using MediaFileClassifier.UseCases.Libraries.CheckFolderAvailability;
using MediaFileClassifier.UseCases.Metadata;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Metadata.GetBulkMetadata;
using MediaFileClassifier.UseCases.Metadata.GetItemMetadata;
using MediaFileClassifier.UseCases.Metadata.UndoBulkEdit;
using TimelineMarker = MediaFileClassifier.Ui.Controls.TimelineMarker;
using TimelineMarkerKind = MediaFileClassifier.Ui.Controls.TimelineMarkerKind;
using MediatR;
using SkiaSharp;

namespace MediaFileClassifier.Ui.Tests.Details;

/// <summary>
/// Tests for the preview and details panel (E14-S05): it follows the focused item, shows the selection count, loads
/// a screen-sized preview then full resolution when zoomed, falls back to the thumbnail (D025), and keeps its
/// layout in the shell layout.
/// </summary>
public sealed class DetailsPanelTests : IDisposable
{
    private readonly TemporaryFolder temp = new();

    public void Dispose()
    {
        temp.Dispose();
    }

    [Fact]
    public Task Panel_DisposedTwice_DoesNotThrow() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 3);
        bed.Select(1, SelectionGesture.Replace);

        // The container disposes it as itself and as IItemOpener; the second time used to cancel a disposed token (MFC-1006).
        bed.Panel.Dispose();
        bed.Panel.Dispose();
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task CompareRunsLink_IsOfferedOnlyWhenAnAnalyzerKeptAPreviousRun_AndOpensTheComparison(bool hasPreviousRun) => TestApp.RunAsync(() =>
    {
        var host = new RecordingComparisonHost();
        var bed = new Bed(this, 3, runComparison: host) { HasPreviousRun = hasPreviousRun };

        bed.Select(1, SelectionGesture.Replace);
        bed.Wait(bed.Panel.Editor.Loading);

        Assert.Equal(hasPreviousRun, bed.Panel.CanCompareRuns);
        bed.Panel.CompareRunsCommand.Execute(null);
        Assert.Equal(hasPreviousRun ? [bed.Source.Ids[1]] : [], host.Shown);

        // Several items selected: the editor is the bulk one, without the link.
        bed.Select(2, SelectionGesture.Range);
        Assert.False(bed.Panel.CanCompareRuns);
    });

    [Fact]
    public Task Panel_FollowsTheFocusedItem_ShowsTheCount_AndLeavesTheRegionWhenNothingIsSelected() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 10);

        bed.Select(2, SelectionGesture.Replace);
        Assert.Equal(bed.Source.Ids[2], bed.Panel.Item?.Id);
        Assert.Same(bed.Panel, bed.Regions.Details);
        Assert.Null(bed.Panel.SelectedCountText);
        Assert.Equal(("IMG_2.png", null), (bed.Panel.Title, bed.Panel.Subtitle));

        bed.Select(4, SelectionGesture.Range);
        Assert.Equal(bed.Source.Ids[4], bed.Panel.Item?.Id);
        Assert.Equal("3 items selected", bed.Panel.SelectedCountText);

        bed.Selection.Clear();
        bed.Settle();
        Assert.Null(bed.Panel.Item);
        Assert.Null(bed.Regions.Details);
    });

    [Fact]
    public Task AnimatedItem_Plays_AndStopsWhenTheSelectionChanges_OrTheSelectionIsCleared() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 3);
        bed.AnimatedFile = CopySample("gif-variable-delays.gif");

        bed.Select(0, SelectionGesture.Replace);
        var animation = bed.Panel.Animation;
        Assert.NotNull(animation);
        Assert.True(animation.IsPlaying);
        Assert.Equal(13, animation.FrameCount);
        Assert.False(bed.Panel.IsAnimationTooLarge);
        Assert.False(bed.Panel.IsZoomAvailable);

        // Another item: the animation stops and lets its frames go.
        bed.AnimatedFile = null;
        bed.Select(1, SelectionGesture.Replace);
        Assert.Null(bed.Panel.Animation);
        Assert.False(animation.IsPlaying);
        Assert.Null(animation.PlaybackSource);
        Assert.True(bed.Panel.IsZoomAvailable);

        bed.AnimatedFile = CopySample("gif-variable-delays.gif");
        bed.Select(2, SelectionGesture.Replace);
        Assert.NotNull(bed.Panel.Animation);
        bed.Selection.Clear();
        bed.Settle();
        Assert.Null(bed.Panel.Animation);
    });

    [Fact]
    public Task EjectRequest_ClosesAPlayingAnimationsFile_BeforeItReturns_AndACancelledEjectPlaysItAgain() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 1);
        bed.AnimatedFile = CopySample("gif-variable-delays.gif");
        bed.Select(0, SelectionGesture.Replace);
        var animation = bed.Panel.Animation;
        Assert.NotNull(animation);
        var registration = Assert.Single(bed.Ejects.Registrations);
        Assert.Equal(temp.Path, registration.Folder.Id);

        // MFC-138: the animation held its file open, so Windows refused to eject the drive.
        registration.RequestEject();
        Assert.Null(bed.Panel.Animation);
        Assert.False(animation.IsPlaying);
        using (new FileStream(bed.AnimatedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            // Nothing in the app holds the file any more.
        }

        Assert.NotNull(bed.Panel.PreviewBitmap);
        Assert.Equal("Showing the thumbnail: the drive of Photos is being ejected.", bed.Panel.PreviewNote);

        registration.CancelEject();
        Pump.Until(() => bed.Panel.Animation is not null);
        Assert.Null(bed.Panel.PreviewNote);
        Assert.Same(registration, Assert.Single(bed.Ejects.Registrations));
        Assert.False(registration.IsDisposed);
    });

    [Fact]
    public Task EjectRequest_ReleasesTheVideoPlayer_AndACancelledEjectOpensTheVideoAgain() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 1, withVideo: true) { Type = MediaType.Video };
        bed.Select(0, SelectionGesture.Replace);
        Pump.Until(() => bed.Players.Players.Count == 1 && bed.Players.Player.Requests.Count > 0);
        var player = bed.Players.Player;
        Assert.StartsWith("Open ", player.Requests[0], StringComparison.Ordinal);

        Assert.Single(bed.Ejects.Registrations).RequestEject();
        Assert.True(player.IsDisposed);
        Assert.False(bed.Video!.IsActive);
        Assert.Equal("Showing the thumbnail: the drive of Photos is being ejected.", bed.Panel.PreviewNote);

        bed.Ejects.Registrations[0].CancelEject();
        Pump.Until(() => bed.Players.Players.Count == 2 && bed.Players.Player.Requests.Count > 0);
        Assert.StartsWith("Open ", bed.Players.Player.Requests[0], StringComparison.Ordinal);
        Assert.True(bed.Video.IsActive);
        Assert.Null(bed.Panel.PreviewNote);
    });

    [Fact]
    public Task EjectListening_OnlyForVideosAndAnimations_AndEndsWithTheSelection() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 3);

        // A still image is read whole and closed, so nothing needs to let go of it.
        bed.Select(0, SelectionGesture.Replace);
        Assert.Empty(bed.Ejects.Registrations);

        bed.AnimatedFile = CopySample("gif-variable-delays.gif");
        bed.Select(1, SelectionGesture.Replace);
        var registration = Assert.Single(bed.Ejects.Registrations);

        // Another animation in the same folder keeps the registration; a still image ends it.
        bed.Select(2, SelectionGesture.Replace);
        Assert.Same(registration, Assert.Single(bed.Ejects.Registrations));
        bed.AnimatedFile = null;
        bed.Select(0, SelectionGesture.Replace);
        Assert.True(registration.IsDisposed);

        // A late request of the ended registration changes nothing.
        registration.RequestEject();
        Assert.Null(bed.Panel.PreviewNote);

        // An offline animation, and a folder that can't be registered, have nothing to listen to.
        bed.AnimatedFile = CopySample("gif-variable-delays.gif");
        bed.Availability = ItemAvailability.Offline;
        bed.Select(1, SelectionGesture.Replace);
        bed.Availability = ItemAvailability.Available;
        bed.Ejects.Unsupported = true;
        bed.Select(2, SelectionGesture.Replace);
        Assert.Single(bed.Ejects.Registrations);
        Assert.NotNull(bed.Panel.Animation);

        bed.Panel.Dispose();
    });

    [Fact]
    public Task Dispose_EndsTheEjectRegistration() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 1);
        bed.AnimatedFile = CopySample("gif-variable-delays.gif");
        bed.Select(0, SelectionGesture.Replace);

        bed.Panel.Dispose();
        Assert.True(Assert.Single(bed.Ejects.Registrations).IsDisposed);
    });

    [Fact]
    public Task AnimatedItem_Pauses_WhenThePreviewOrThePanelCollapses() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 2);
        bed.AnimatedFile = CopySample("gif-variable-delays.gif");
        bed.Select(0, SelectionGesture.Replace);
        var animation = bed.Panel.Animation!;
        Assert.True(animation.IsPlaying);

        bed.Panel.IsPreviewExpanded = false;
        Assert.False(animation.IsPlaying);

        bed.Panel.IsPreviewExpanded = true;
        animation.Play();
        Assert.True(animation.IsPlaying);
        bed.Layout.Details.Collapse();
        Assert.False(animation.IsPlaying);
    });

    [Fact]
    public Task AnimatedItem_InTheView_ShowsThePlayerAndControls_AndSpaceCommaPeriodPlayAndStep() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 2);
        bed.AnimatedFile = CopySample("gif-variable-delays.gif");
        bed.Select(0, SelectionGesture.Replace);
        var view = new DetailsPanelView { DataContext = bed.Panel };
        var window = new Window { Width = 400, Height = 800, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var animation = bed.Panel.Animation!;

        var player = view.FindControl<AnimatedImage>("AnimationPlayer")!;
        Assert.True(player.IsEffectivelyVisible);
        Assert.True(player.IsPlaying);
        Assert.False(view.FindControl<TextBlock>("ZoomText")!.IsEffectivelyVisible);
        Assert.True(view.FindControl<Button>("PlayPauseButton")!.IsEffectivelyVisible);

        // Keys on the preview: Space pauses, . steps forward, , steps back, Space plays again.
        var preview = view.GetVisualDescendants().OfType<ZoomImage>().Single();
        void Press(Key key) => preview.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
        Press(Key.Space);
        Assert.False(animation.IsPlaying);
        Assert.False(player.IsEffectivelyVisible);

        // Paused wherever the system clock got to: on a loaded machine that may be past the first frame.
        var paused = animation.FrameIndex;
        Press(Key.OemPeriod);
        Press(Key.OemPeriod);
        Assert.Equal((paused + 2) % animation.FrameCount, animation.FrameIndex);
        Press(Key.OemComma);
        Assert.Equal((paused + 1) % animation.FrameCount, animation.FrameIndex);
        Press(Key.Space);
        Assert.True(animation.IsPlaying);

        // The control swapped its source twice by now: the frames it played from must still be ours to show.
        Press(Key.Space);
        for (var i = 0; i < animation.FrameCount; i++)
        {
            Press(Key.OemPeriod);
            Assert.True(animation.CurrentFrame!.PixelSize.Width > 0);
        }

        // Buttons do the same.
        view.FindControl<Button>("StepForwardButton")!.Command!.Execute(null);
        Assert.False(animation.IsPlaying);
        window.Close();
    });

    [Fact]
    public Task AnimatedPreview_KeepsCommaAndPeriod_AgainstAGeneralShortcut() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 2);
        bed.AnimatedFile = CopySample("gif-variable-delays.gif");
        bed.Select(0, SelectionGesture.Replace);
        var view = new DetailsPanelView { DataContext = bed.Panel };
        var window = new Window { Width = 400, Height = 800, Content = view };
        var ran = KeyProbe.Attach(window, KeyProbe.Chord(PhysicalKey.Comma), KeyProbe.Chord(PhysicalKey.Period), KeyProbe.Chord(PhysicalKey.Q));
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.True(view.GetVisualDescendants().OfType<ZoomImage>().Single().Focus());

        window.KeyPressQwerty(PhysicalKey.Period, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.Comma, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.Q, RawInputModifiers.None);

        Assert.Equal([KeyProbe.Chord(PhysicalKey.Q)], ran);
        window.Close();
    });

    [Fact]
    public Task AnimatedItem_SelectedWhileThePreviewIsCollapsed_DoesNotPlay() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 1);
        bed.Panel.IsPreviewExpanded = false;
        bed.AnimatedFile = CopySample("gif-variable-delays.gif");

        bed.Select(0, SelectionGesture.Replace);

        Assert.NotNull(bed.Panel.Animation);
        Assert.False(bed.Panel.Animation.IsPlaying);
    });

    [Fact]
    public Task AnimatedItem_OneFrameOnly_ShowsTheUsualOriginal() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 1);
        bed.AnimatedFile = CopySample("gif-static.gif");

        bed.Select(0, SelectionGesture.Replace);

        Assert.Null(bed.Panel.Animation);
        Assert.NotEqual(PreviewKind.Thumbnail, bed.Panel.PreviewKind);
    });

    [Fact]
    public Task AnimatedItem_TooLarge_ShowsTheFirstFrameWithANote() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 1);
        var path = temp.Combine("huge.gif");
        File.WriteAllBytes(path, AnimatedPreviewTests.HugeGif(16000, 16000));
        bed.AnimatedFile = path;

        bed.Select(0, SelectionGesture.Replace);

        Assert.Null(bed.Panel.Animation);
        Assert.True(bed.Panel.IsAnimationTooLarge);
        Assert.Contains("over the 256 MB limit", bed.Panel.PreviewNote);
    });

    [Fact]
    public Task Preview_DecodesTheOriginalAtScreenSize_ThenAtFullResolutionWhenZoomedIn() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 3);
        bed.Panel.ScreenPixels = 100;

        bed.Select(1, SelectionGesture.Replace);

        Assert.Equal(PreviewKind.ScreenSized, bed.Panel.PreviewKind);
        Assert.Equal(new PixelSize(100, 75), bed.Panel.PreviewBitmapSize);
        Assert.Equal(ImageOrientation.Rotate90, bed.Panel.PreviewOrientation);
        Assert.Equal(new Size(300, 400), bed.Panel.PreviewImageSize);

        // Fitted in a small preview, the screen-sized bitmap is enough; at 100% it isn't.
        bed.Wait(bed.Panel.OnZoomChangedAsync(0.2));
        Assert.Equal(PreviewKind.ScreenSized, bed.Panel.PreviewKind);
        bed.Wait(bed.Panel.OnZoomChangedAsync(1));
        Assert.Equal(PreviewKind.FullResolution, bed.Panel.PreviewKind);
        Assert.Equal(new PixelSize(400, 300), bed.Panel.PreviewBitmapSize);
    });

    [Fact]
    public Task Preview_WithoutExtractedDimensions_TakesTheOriginalsSize() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 3) { WithoutTechnical = true };
        bed.Panel.ScreenPixels = 100;

        bed.Select(1, SelectionGesture.Replace);
        Assert.Equal(new Size(400, 300), bed.Panel.PreviewImageSize);
        bed.Wait(bed.Panel.OnZoomChangedAsync(1));
        Assert.Equal(PreviewKind.FullResolution, bed.Panel.PreviewKind);

        bed.Select(1, SelectionGesture.FocusOnly);
        Assert.Equal(new Size(400, 300), bed.Panel.PreviewImageSize);
    });

    [Theory]
    [InlineData(ItemAvailability.Offline, "Showing the thumbnail: the folder Photos is offline.")]
    [InlineData(ItemAvailability.Missing, "Showing the thumbnail: the file is missing.")]
    public Task Preview_ForAnUnavailableFile_ShowsTheThumbnail(ItemAvailability availability, string note) => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 3);
        bed.Availability = availability;

        bed.Select(0, SelectionGesture.Replace);

        Assert.Equal(PreviewKind.Thumbnail, bed.Panel.PreviewKind);
        Assert.Equal(ImageOrientation.Normal, bed.Panel.PreviewOrientation);
        Assert.Equal(note, bed.Panel.PreviewNote);
        Assert.Equal(0, bed.Decoder.Decodes);

        // Only the thumbnail shows, so 1:1 is the thumbnail's own pixels, also after a refresh.
        Assert.Equal(default, bed.Panel.PreviewImageSize);
        bed.Select(0, SelectionGesture.FocusOnly);
        Assert.Equal(default, bed.Panel.PreviewImageSize);
    });

    [Theory]
    [InlineData(ItemAvailability.Offline, "Backup-2TB", "Showing the thumbnail: the folder Photos is offline.", "The folder Photos is offline. Connect drive 'Backup-2TB' to open these moments in a player.")]
    [InlineData(ItemAvailability.Offline, null, "Showing the thumbnail: the folder Photos is offline.", "The folder Photos is offline, so these moments can't be opened in a player until it's back.")]
    [InlineData(ItemAvailability.Missing, null, "Showing the thumbnail: the file is missing.", "The file is missing, so these moments can't be opened in a player.")]
    public Task UnavailableVideo_SaysWhyInThePreviewAndTheStrip_AndItsMomentsStaySelectable(ItemAvailability availability, string? label, string note, string reason) => TestApp.RunAsync(() =>
    {
        // MFC-1007: before, the strip listed the keyframes with no Open in player and no reason, and a chosen one did nothing.
        var bed = new Bed(this, 3, withStrip: true) { Availability = availability, Type = MediaType.Video, VolumeLabel = label };

        bed.Select(0, SelectionGesture.Replace);
        Pump.Until(() => bed.Strip!.HasKeyframes);

        var strip = bed.Strip!;
        Assert.Equal(note, bed.Panel.PreviewNote);
        Assert.True(strip.IsFallback);
        Assert.False(strip.CanOpenPlayer);
        Assert.Equal(reason, strip.UnavailableNote);

        strip.Choose(strip.Keyframes[0]);
        Assert.Equal("Selected moment: 02:37", strip.MomentText);
    });

    [Fact]
    public Task OpenInPlayer_ChosenPlayer_OpensWhereTheInAppPlayerIs_AndPausesIt() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 2, withStrip: true, withVideo: true, player: VideoPlayerKind.Vlc) { Type = MediaType.Video };
        bed.Select(0, SelectionGesture.Replace);
        Pump.Until(() => bed.Players.Players.Count == 1 && bed.Players.Player.Requests.Count > 0 && bed.Strip!.HasKeyframes);
        var player = bed.Players.Player;
        player.SetState(PlaybackState.Playing, TimeSpan.FromMinutes(5));
        Pump.Until(() => bed.Video!.IsReady);
        player.SetPosition(TimeSpan.FromSeconds(84));
        Pump.Until(() => bed.Video!.Position == TimeSpan.FromSeconds(84));

        Assert.True(bed.Panel.ShowsPlayerBarButton);
        Assert.Equal("Open in VLC", bed.Panel.PlayerButtonText);
        Assert.Equal("Open in VLC at 01:24, opens another app", bed.Panel.PlayerButtonName);
        var task = bed.Panel.OpenShownInPlayerCommand.ExecuteAsync(null);
        Pump.Until(() => task.IsCompleted);

        Assert.Equal(TimeSpan.FromSeconds(84), Assert.Single(bed.ExternalPlayers.Started).Start);
        Assert.Equal("Pause", player.Requests[^1]);
        Assert.Null(bed.Clipboard.Text);
    });

    [Theory]
    [InlineData(VideoPlayerKind.Vlc)]
    [InlineData(VideoPlayerKind.Default)]
    public Task OpenInPlayer_WithoutInAppPlayback_OpensASecondBeforeTheMatch(VideoPlayerKind kind) => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 2, withStrip: true, player: kind) { Type = MediaType.Video };
        bed.Source.Matches[bed.Source.Ids[0]] = new ResultMatch(SearchFields.None, IsSemantic: true, IsLessRelevant: false)
        {
            KeyframeMoment = new MatchMoment(TimeSpan.FromSeconds(157), MomentKind.Keyframe),
        };
        bed.Select(0, SelectionGesture.Replace);
        Pump.Until(() => bed.Strip!.HasKeyframes && bed.Panel.MatchBar.Action == MatchBarAction.OpenInPlayer);

        Assert.False(bed.Panel.ShowsPlayerBarButton);
        Assert.Equal(TimeSpan.FromSeconds(156), bed.Panel.PlayerMomentOf(bed.Source.Ids[0]));
        var task = bed.Strip!.OpenInPlayerAsync();
        Pump.Until(() => task.IsCompleted);

        if (kind == VideoPlayerKind.Vlc)
        {
            Assert.Equal(TimeSpan.FromSeconds(156), Assert.Single(bed.ExternalPlayers.Started).Start);
            Assert.Equal("Selected moment: 02:37", bed.Strip.MomentText);
        }
        else
        {
            Assert.Empty(bed.ExternalPlayers.Started);
            Assert.Equal("Copied 02:36. Seek to it in your player.", bed.Strip.MomentText);
        }
    });

    [Fact]
    public Task PlayerButtonText_FollowsTheSetting_AndNamesNoPlayerForAnAnimation() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 2, withStrip: true, player: VideoPlayerKind.Vlc) { Type = MediaType.Video };
        bed.Select(0, SelectionGesture.Replace);
        Pump.Until(() => bed.Strip!.HasKeyframes);

        bed.PlayerSettings.SetValue(KnownSettings.VideoPlayer, VideoPlayerKind.Mpv);
        Pump.Until(() => bed.Panel.PlayerButtonText == "Open in mpv");

        bed.Type = MediaType.AnimatedImage;
        bed.Select(1, SelectionGesture.Replace);
        Pump.Until(() => bed.Panel.PlayerButtonText == "Open in player");
    });

    [Fact]
    public Task PlayerBarButton_IsHiddenWhileSeveralItemsAreSelected() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 2, withStrip: true, withVideo: true, player: VideoPlayerKind.Vlc) { Type = MediaType.Video };
        bed.Select(0, SelectionGesture.Replace);
        Pump.Until(() => bed.Players.Players.Count == 1 && bed.Players.Player.Requests.Count > 0 && bed.Strip!.HasKeyframes);
        Assert.True(bed.Panel.ShowsPlayerBarButton);

        bed.Select(1, SelectionGesture.Toggle);

        Assert.True(bed.Panel.IsBulk);
        Assert.False(bed.Panel.ShowsPlayerBarButton);
    });

    [Fact]
    public Task PlayerButtonName_OfALargeAnimation_NamesNoExternalPlayer() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 1, withStrip: true, player: VideoPlayerKind.Vlc) { Type = MediaType.AnimatedImage };
        bed.Select(0, SelectionGesture.Replace);
        Pump.Until(() => bed.Strip!.HasKeyframes);

        Assert.Equal("Open in player, opens another app", bed.Panel.PlayerButtonName);
    });

    [Fact]
    public Task SearchResult_VideoOpensPausedJustBeforeTheBestKeyframe_WithTheMatchBar() => TestApp.RunAsync(() =>
    {
        // E09-S06-T03: something that appears only at the end of the video opens it there.
        var bed = new Bed(this, 2, withStrip: true, withVideo: true) { Type = MediaType.Video };
        bed.Source.Matches[bed.Source.Ids[0]] = new ResultMatch(SearchFields.None, IsSemantic: true, IsLessRelevant: false)
        {
            KeyframeMoment = new MatchMoment(TimeSpan.FromSeconds(157), MomentKind.Keyframe),
        };

        bed.Select(0, SelectionGesture.Replace);
        Pump.Until(() => bed.Players.Players.Count == 1 && bed.Players.Player.Requests.Count > 0 && bed.Strip!.HasKeyframes);

        var player = bed.Players.Player;
        Assert.EndsWith(" 00:02:36 paused", player.Requests[0], StringComparison.Ordinal);
        var bar = bed.Panel.MatchBar;
        Assert.True(bar.IsVisible);
        Assert.Equal("Matched at 02:37 · Visual match", bar.Text);
        Assert.Equal("Opened at the matched moment, 02:37.", bar.AccessibleName);
        Assert.Equal(MatchBarAction.Seek, bar.Action);
        Assert.False(bar.ToggleCommand.CanExecute(null));
        Pump.Until(() => bed.Video!.Markers.Any(marker => marker.Kind == TimelineMarkerKind.Match));
        Assert.Equal(new TimelineMarker(TimeSpan.FromSeconds(157), TimelineMarkerKind.Match, "Match at 02:37"), bed.Video!.Markers[^1]);
        var best = Assert.Single(bed.Strip!.Keyframes);
        Assert.True(best.IsBestMatch);
        Assert.True(best.IsSelected);
        Assert.Equal("Keyframe at 02:37, best match", best.Name);
        Assert.Null(bed.Strip.MomentText);

        // Back to start and Go to match seek paused, once the video is open.
        player.SetState(PlaybackState.Paused, TimeSpan.FromMinutes(5));
        Pump.Until(() => bar.CanSeek);
        Assert.Equal("Back to start, 00:00", bar.ToggleName);
        bar.ToggleCommand.Execute(null);
        Assert.Equal(["Pause", "Seek 00:00:00"], player.Requests[^2..]);
        Assert.Equal("Go to match", bar.ToggleText);
        Assert.Equal("Go to match, 02:37", bar.ToggleName);
        bar.ToggleCommand.Execute(null);
        Assert.Equal(["Pause", "Seek 00:02:36"], player.Requests[^2..]);
        Assert.Equal("Back to start", bar.ToggleText);

        // A browsed item has no bar or match marker.
        bed.Select(1, SelectionGesture.Replace);
        Assert.False(bar.IsVisible);
        Assert.Null(bed.Video.MatchMoment);
    });

    [Fact]
    public Task SearchResult_WithoutInAppPlayback_PreselectsTheMoment_AndOffersOpenInPlayer_WithoutCopying() => TestApp.RunAsync(() =>
    {
        // D887: the time shows, and is copied only when the user opens the player.
        var bed = new Bed(this, 1, withStrip: true) { Type = MediaType.Video };
        bed.Source.Matches[bed.Source.Ids[0]] = new ResultMatch(SearchFields.None, IsSemantic: true, IsLessRelevant: false)
        {
            KeyframeMoment = new MatchMoment(TimeSpan.FromSeconds(157), MomentKind.Keyframe),
        };

        bed.Select(0, SelectionGesture.Replace);
        Pump.Until(() => bed.Strip!.HasKeyframes);

        var strip = bed.Strip!;
        Assert.Equal(MatchBarAction.OpenInPlayer, bed.Panel.MatchBar.Action);
        Assert.True(bed.Panel.MatchBar.ShowsOpenInPlayer);
        Assert.True(strip.HasMatchBar);
        Assert.False(strip.ShowsOpenInPlayer);
        Assert.True(strip.CanOpenPlayer);
        Assert.Equal("Selected moment: 02:37", strip.MomentText);
        Assert.False(strip.IsMomentCopied);
    });

    [Fact]
    public Task SearchResult_AnimatedImage_TagsTheBestFrame_WithoutAButton() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 1, withStrip: true) { Type = MediaType.AnimatedImage };
        bed.Source.Matches[bed.Source.Ids[0]] = new ResultMatch(SearchFields.None, IsSemantic: true, IsLessRelevant: false)
        {
            KeyframeMoment = new MatchMoment(TimeSpan.FromSeconds(157), MomentKind.Keyframe),
        };

        bed.Select(0, SelectionGesture.Replace);
        Pump.Until(() => bed.Strip!.HasKeyframes);

        Assert.Equal("Best frame at 02:37", bed.Panel.MatchBar.Text);
        Assert.Equal(MatchBarAction.None, bed.Panel.MatchBar.Action);
        Assert.False(bed.Strip!.HasMatchBar);
        Assert.True(bed.Strip.Keyframes[0].IsBestMatch);
        Assert.False(bed.Strip.Keyframes[0].IsSelected);
    });

    [Fact]
    public Task SearchResult_WhenTheResultsChangeUnderTheSelection_TheBarAndMarksFollow_WithoutSeeking() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 1, withStrip: true, withVideo: true) { Type = MediaType.Video };
        var id = bed.Source.Ids[0];
        bed.Source.Matches[id] = new ResultMatch(SearchFields.None, IsSemantic: true, IsLessRelevant: false)
        {
            KeyframeMoment = new MatchMoment(TimeSpan.FromSeconds(157), MomentKind.Keyframe),
        };

        bed.Select(0, SelectionGesture.Replace);
        Pump.Until(() => bed.Players.Players.Count == 1 && bed.Players.Player.Requests.Count > 0 && bed.Strip!.HasKeyframes);
        var requests = bed.Players.Player.Requests.Count;
        Assert.True(bed.Panel.MatchBar.IsVisible);

        // The search was cleared: the same video stays selected, but nothing matched it any more.
        bed.Source.Matches.Clear();
        bed.Source.RaiseChanged();
        Pump.Until(() => !bed.Panel.MatchBar.IsVisible);

        Assert.Null(bed.Video!.MatchMoment);
        Assert.False(bed.Strip!.Keyframes[0].IsBestMatch);
        Assert.Equal(requests, bed.Players.Player.Requests.Count);
    });

    [Fact]
    public Task SearchResult_TranscriptMatch_OpensAtTheSpokenWords_SelectsTheLine_AndTheLinesSeek() => TestApp.RunAsync(() =>
    {
        // E09-S06-T04: a transcript match opens the video at the words.
        var bed = new Bed(this, 1, withVideo: true, withTranscript: true) { Type = MediaType.Video };
        bed.Source.Matches[bed.Source.Ids[0]] = new ResultMatch(SearchFields.Transcript, IsSemantic: false, IsLessRelevant: false)
        {
            TranscriptMoment = new MatchMoment(TimeSpan.FromSeconds(30), MomentKind.Transcript, 2),
            MatchedTerms = ["sunset"],
        };

        bed.Select(0, SelectionGesture.Replace);
        Pump.Until(() => bed.Players.Players.Count == 1 && bed.Players.Player.Requests.Count > 0 && bed.Panel.Transcript!.Rows.Count == 3);

        var player = bed.Players.Player;
        Assert.EndsWith(" 00:00:29 paused", player.Requests[0], StringComparison.Ordinal);
        Assert.Equal("Matched at 00:30 · Transcript", bed.Panel.MatchBar.Text);
        Assert.True(bed.Panel.MatchBar.IsTranscript);
        Assert.Same(bed.Panel.Transcript!.Rows[2], bed.Panel.Transcript.SelectedRow);

        // Selecting the line on opening did not seek again; choosing another line seeks there, paused.
        var requests = player.Requests.Count;
        player.SetState(PlaybackState.Paused, TimeSpan.FromMinutes(1));
        Pump.Until(() => bed.Panel.MatchBar.CanSeek);
        requests = player.Requests.Count;
        bed.Panel.Transcript.SelectedRow = bed.Panel.Transcript.Rows[1];
        Assert.Equal(["Pause", "Seek 00:00:14"], player.Requests[^2..]);
        Assert.True(player.Requests.Count > requests);
    });

    [Fact]
    public Task WhyCard_TranscriptRow_JumpsToTheWords_AndOpenInTranscriptShowsTheTabAtTheSegment() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 1, withVideo: true, withTranscript: true) { Type = MediaType.Video };
        bed.Source.Matches[bed.Source.Ids[0]] = new ResultMatch(SearchFields.Transcript, IsSemantic: false, IsLessRelevant: false)
        {
            TranscriptMoment = new MatchMoment(TimeSpan.FromSeconds(30), MomentKind.Transcript, 2),
            MatchedTerms = ["sunset"],
        };
        bed.Select(0, SelectionGesture.Replace);
        Pump.Until(() => bed.Players.Players.Count == 1 && bed.Players.Player.Requests.Count > 0 && bed.Panel.Transcript!.Rows.Count == 3);
        bed.Panel.Transcript!.ShowSegment(null);
        bed.Players.Player.SetState(PlaybackState.Paused, TimeSpan.FromMinutes(1));
        Pump.Until(() => bed.Panel.MatchBar.CanSeek);

        // The card's row is filled from the editor's transcript text; set it as a load would.
        bed.Panel.Editor.Transcript.Text = "We watched the sunset over the beach.";
        Pump.Until(() => bed.Panel.WhyCard.Rows.Any(row => row.OpenInTranscriptCommand is not null));
        var row = bed.Panel.WhyCard.Rows.Single(row => row.OpenInTranscriptCommand is not null);
        Assert.Equal("Open in transcript", row.OpenInTranscriptText);
        Assert.Equal("00:30", row.MomentText);

        row.JumpCommand!.Execute(null);
        Assert.Equal(["Pause", "Seek 00:00:30"], bed.Players.Player.Requests[^2..]);
        Assert.Equal(0, bed.Panel.SelectedTab);

        row.OpenInTranscriptCommand!.Execute(null);
        Assert.Equal((int)DetailsTab.Transcript, bed.Panel.SelectedTab);
        Assert.Same(bed.Panel.Transcript!.Rows[2], bed.Panel.Transcript.SelectedRow);
    });

    [Fact]
    public Task WhyCard_ClickingARow_FocusesItsEditorField_AndAFieldRowScrollsToIt() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 1);
        bed.Source.Matches[bed.Source.Ids[0]] = new ResultMatch(SearchFields.Description | SearchFields.OcrText, IsSemantic: false, IsLessRelevant: false) { MatchedTerms = ["sunset"] };
        bed.Select(0, SelectionGesture.Replace);
        bed.Wait(bed.Panel.OpenAsync(bed.Source.Ids[0]));
        var view = new DetailsPanelView { DataContext = bed.Panel };
        var window = new Window { Width = 400, Height = 800, Content = view };
        window.Show();
        bed.Settle();
        bed.Panel.Editor.Descriptive.Single(field => field.Field == DescriptiveField.Description).Text = "A sunset over the beach.";
        bed.Panel.Editor.Descriptive.Concat(bed.Panel.Editor.Analysis).Single(field => field.Field == DescriptiveField.OcrText).Text = "SUNSET BAR";
        Pump.Until(() => bed.Panel.WhyCard.Rows.Count == 2);
        Dispatcher.UIThread.RunJobs();

        // A click on the description row (its excerpt) lands in the description box.
        var rowText = view.GetVisualDescendants().OfType<MediaFileClassifier.Ui.Controls.HighlightedText>().Single(text => text.IsEffectivelyVisible && text.DataContext is MatchRowViewModel { FocusFieldCommand: not null } row && row.Label == "Description");
        var point = rowText.TranslatePoint(new Point(4, 4), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        AssertFocused(DescriptiveField.Description);

        // The OCR row's command lands in the OCR box, further down.
        bed.Panel.WhyCard.Rows.Single(row => row.Label == "Text in the image").FocusFieldCommand!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        AssertFocused(DescriptiveField.OcrText);

        void AssertFocused(DescriptiveField field)
        {
            var focused = Assert.IsType<TextBox>(window.FocusManager!.GetFocusedElement());
            Assert.Equal(field, Assert.IsType<EditableFieldViewModel>(focused.DataContext).Field);
        }

        window.Close();
    });

    [Fact]
    public Task WhyCard_AFieldRow_IsATabStop_AndEnterOrSpaceFocusesItsEditorField() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 1);
        bed.Source.Matches[bed.Source.Ids[0]] = new ResultMatch(SearchFields.Description | SearchFields.OcrText, IsSemantic: false, IsLessRelevant: false) { MatchedTerms = ["sunset"] };
        bed.Select(0, SelectionGesture.Replace);
        bed.Wait(bed.Panel.OpenAsync(bed.Source.Ids[0]));
        var view = new DetailsPanelView { DataContext = bed.Panel };
        var window = new Window { Width = 400, Height = 800, Content = view };
        window.Show();
        bed.Settle();
        bed.Panel.Editor.Descriptive.Single(field => field.Field == DescriptiveField.Description).Text = "A sunset over the beach.";
        bed.Panel.Editor.Descriptive.Concat(bed.Panel.Editor.Analysis).Single(field => field.Field == DescriptiveField.OcrText).Text = "SUNSET BAR";
        Pump.Until(() => bed.Panel.WhyCard.Rows.Count == 2);
        Dispatcher.UIThread.RunJobs();

        var rows = view.GetVisualDescendants().OfType<Border>().Where(border => border.Classes.Contains("MatchRow") && border.IsEffectivelyVisible).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.True(row.Focusable && row.IsTabStop));

        foreach (var (label, field, key) in new[] { ("Description", DescriptiveField.Description, PhysicalKey.Enter), ("Text in the image", DescriptiveField.OcrText, PhysicalKey.Space) })
        {
            var row = rows.Single(candidate => ((MatchRowViewModel)candidate.DataContext!).Label == label);
            Assert.True(row.Focus(NavigationMethod.Tab));
            window.KeyPressQwerty(key, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            var focused = Assert.IsType<TextBox>(window.FocusManager!.GetFocusedElement());
            Assert.Equal(field, Assert.IsType<EditableFieldViewModel>(focused.DataContext).Field);
        }

        window.Close();
    });

    [Fact]
    public Task TranscriptTab_DoesNotHighlight_WhenOnlyAnotherFieldMatched() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 1, withVideo: true, withTranscript: true) { Type = MediaType.Video };
        bed.Source.Matches[bed.Source.Ids[0]] = new ResultMatch(SearchFields.Title, IsSemantic: false, IsLessRelevant: false) { MatchedTerms = ["14"] };

        bed.Select(0, SelectionGesture.Replace);
        Pump.Until(() => bed.Panel.Transcript!.Rows.Count == 3);

        Assert.Empty(bed.Panel.Transcript!.Terms);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task TranscriptTab_HighlightsTheMatchedTerms_OnlyWhileASearchIsActive(bool searching) => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 1, withVideo: true, withTranscript: true) { Type = MediaType.Video };
        if (searching)
        {
            bed.Source.Matches[bed.Source.Ids[0]] = new ResultMatch(SearchFields.Transcript, IsSemantic: false, IsLessRelevant: false)
            {
                TranscriptMoment = new MatchMoment(TimeSpan.FromSeconds(14), MomentKind.Transcript, 1),
                MatchedTerms = ["14"],
            };
        }

        bed.Select(0, SelectionGesture.Replace);
        Pump.Until(() => bed.Panel.Transcript!.Rows.Count == 3);
        bed.Panel.SelectedTab = (int)DetailsTab.Transcript;
        var view = new DetailsPanelView { DataContext = bed.Panel };
        var window = new Window { Width = 400, Height = 800, Content = view };
        window.Show();
        bed.Settle();
        Dispatcher.UIThread.RunJobs();

        var lines = view.GetVisualDescendants().OfType<MediaFileClassifier.Ui.Controls.SelectableHighlightedText>().ToList();
        Assert.Equal(3, lines.Count);
        var marked = lines.Select(line => string.Concat(line.Inlines!.OfType<Run>().Where(run => run.FontWeight == FontWeight.SemiBold).Select(run => run.Text))).ToList();
        Assert.Equal(searching ? ["", "14", ""] : ["", "", ""], marked);
        Assert.Equal(searching ? ["14"] : [], bed.Panel.Transcript!.Terms);

        // The lines are selectable text, but a click on one still chooses it.
        var point = lines[2].TranslatePoint(new Point(4, 4), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Assert.Same(bed.Panel.Transcript.Rows[2], bed.Panel.Transcript.SelectedRow);
        window.Close();
    });

    [Fact]
    public Task FolderBackOnline_ReloadsTheShownItem_WithoutASelectionChange() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 3, withStrip: true) { Availability = ItemAvailability.Offline, Type = MediaType.Video };
        bed.Select(0, SelectionGesture.Replace);
        Pump.Until(() => bed.Strip!.HasKeyframes);
        Assert.NotNull(bed.Strip!.UnavailableNote);

        // E14-S07-T04: the live check brought the folder back.
        bed.Availability = ItemAvailability.Available;
        bed.FolderStatus.Raise();
        Pump.Until(() => bed.Panel.PreviewNote is null);
        bed.Settle();

        Assert.Null(bed.Strip.UnavailableNote);
        Assert.True(bed.Strip.CanOpenPlayer);
    });

    [Theory]
    [InlineData(MediaType.Video)]
    [InlineData(MediaType.AnimatedImage)]
    public Task AvailableFile_HasNoUnavailableNote(MediaType type) => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 3, withStrip: true) { Type = type };

        bed.Select(0, SelectionGesture.Replace);
        Pump.Until(() => bed.Strip!.HasKeyframes);

        Assert.Null(bed.Strip!.UnavailableNote);
        Assert.Equal(type == MediaType.Video, bed.Strip.CanOpenPlayer);
    });

    [Fact]
    public Task Preview_OfAnUndecodableFile_KeepsTheThumbnail() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 3);
        bed.Corrupt = true;

        bed.Select(0, SelectionGesture.Replace);

        Assert.Equal(PreviewKind.Thumbnail, bed.Panel.PreviewKind);
        Assert.Equal("Showing the thumbnail: the file couldn't be read.", bed.Panel.PreviewNote);
    });

    [Fact]
    public Task Preview_OfAPictureWithoutItsCodec_KeepsTheThumbnail() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 3) { AnimatedFile = SampleMedia.Heic };

        bed.Select(0, SelectionGesture.Replace);

        Assert.Equal(PreviewKind.Thumbnail, bed.Panel.PreviewKind);
        Assert.Equal("Showing the thumbnail: the file couldn't be read.", bed.Panel.PreviewNote);
    });

    [Fact]
    public Task Reselecting_TheSameItem_KeepsItsPreview() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 3);
        bed.Select(1, SelectionGesture.Replace);
        var shown = bed.Panel.PreviewBitmap;

        bed.Select(1, SelectionGesture.FocusOnly);

        Assert.Same(shown, bed.Panel.PreviewBitmap);
        Assert.Equal(1, bed.Decoder.Decodes);
    });

    [Fact]
    public Task SelectionRefresh_WhileTheOriginalDecodes_DoesNotStopIt() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 3);

        // An import refreshes the selection while the item's original is still loading.
        var first = bed.Selection.ApplyAsync(1, SelectionGesture.Replace);
        bed.Wait(first);
        bed.Wait(bed.Selection.ApplyAsync(1, SelectionGesture.FocusOnly));
        Pump.Until(() => bed.Panel.PreviewKind == PreviewKind.FullResolution);

        Assert.Equal(1, bed.Decoder.Decodes);
    });

    [Fact]
    public Task Open_ShowsAHiddenOrCollapsedPanelAndPreview_AndAsksForFocus() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 3);
        var focusRequests = 0;
        bed.Panel.FocusRequested += (_, _) => focusRequests++;
        bed.Layout.Details.IsVisible = false;

        bed.Wait(bed.Panel.OpenAsync(bed.Source.Ids[0]));
        Assert.True(bed.Layout.Details.IsExpanded);

        bed.Layout.Details.Collapse();
        bed.Layout.IsDetailsPreviewCollapsed = true;
        bed.Wait(bed.Panel.OpenAsync(bed.Source.Ids[0]));
        Assert.True(bed.Layout.Details.IsExpanded);
        Assert.False(bed.Layout.IsDetailsPreviewCollapsed);
        Assert.Equal(2, focusRequests);
    });

    [Fact]
    public Task Reload_AfterAnEditInAnotherView_ShowsTheNewValue_OnlyForTheShownItem() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 3);
        bed.Select(1, SelectionGesture.Replace);
        bed.ItemTitle = "Rex";

        bed.Panel.Reload([bed.Source.Ids[2]]);
        bed.Settle();
        Assert.Null(bed.Panel.Item?.Title);

        bed.Panel.Reload([bed.Source.Ids[0], bed.Source.Ids[1]]);
        bed.Settle();
        Assert.Equal(("Rex", "IMG_1.png"), (bed.Panel.Title, bed.Panel.Subtitle));
    });

    [Fact]
    public Task EditMetadataCommand_NeedsASelection_ShowsTheOverviewTab_AndAsksTheEditorForFocus() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 2);
        bed.Select(0, SelectionGesture.Replace);
        var requests = 0;
        bed.Panel.EditRequested += (_, _) => requests++;
        bed.Layout.Details.Collapse();
        bed.Layout.DetailsTab = DetailsTab.Technical;
        var edit = bed.Registry[MetadataEditorCommands.Edit];

        Assert.True(edit.IsApplicable);
        bed.Wait(edit.ExecuteAsync());

        Assert.Equal(1, requests);
        Assert.Equal(DetailsTab.Overview, bed.Layout.DetailsTab);
        Assert.False(bed.Layout.Details.IsCollapsed);

        bed.Select(0, SelectionGesture.Toggle);
        Assert.False(edit.IsApplicable);
    });

    [Fact]
    public Task SaveAndCancelCommands_ApplyOnlyWhileTheEditorHasUnsavedChanges() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 1);
        bed.Select(0, SelectionGesture.Replace);
        bed.Wait(bed.Panel.Editor.Loading);
        var save = bed.Registry[MetadataEditorCommands.Save];
        var cancel = bed.Registry[MetadataEditorCommands.Cancel];
        Assert.False(save.IsApplicable);

        bed.Panel.Editor.AddTag("new");

        Assert.True(save.IsApplicable);
        Assert.True(cancel.IsApplicable);

        bed.Wait(cancel.ExecuteAsync());

        Assert.False(save.IsApplicable);
        Assert.False(cancel.IsApplicable);
    });

    [Fact]
    public Task SaveAndCancelCommands_InBulkMode_FollowTheBulkEditor_AndSaveAsksFirstForManyItems() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 30) { BulkView = BulkMetadataView.Empty with { ItemCount = 30 } };
        bed.Select(0, SelectionGesture.Replace);
        bed.Select(29, SelectionGesture.Range);
        bed.Wait(bed.Panel.BulkEditor.Loading);
        var save = bed.Registry[MetadataEditorCommands.Save];
        var cancel = bed.Registry[MetadataEditorCommands.Cancel];
        var undo = bed.Registry[MetadataEditorCommands.UndoBulk];
        Assert.False(save.IsApplicable);
        Assert.False(undo.IsApplicable);

        bed.Panel.BulkEditor.AddTag("trip");

        Assert.True(save.IsApplicable);
        Assert.True(cancel.IsApplicable);

        bed.Wait(save.ExecuteAsync());

        Assert.True(bed.Panel.BulkEditor.IsConfirming);

        bed.Wait(cancel.ExecuteAsync());

        Assert.False(bed.Panel.BulkEditor.IsDirty);
        Assert.False(save.IsApplicable);
        Assert.False(bed.Panel.Editor.IsDirty);
    });

    [Fact]
    public Task UndoShortcut_WorksOnlyInBulkMode_ButEditUndoWorksWheneverThereIsSomethingToUndo() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 30) { BulkView = BulkMetadataView.Empty with { ItemCount = 30 } };
        var menu = bed.Registry[MetadataEditorCommands.UndoBulk];
        var shortcut = bed.Registry[MetadataEditorCommands.UndoBulkShortcut];
        bed.Select(0, SelectionGesture.Replace);
        bed.Wait(bed.Panel.Editor.Loading);
        Assert.False(menu.IsApplicable);

        bed.Undo.Set(new Dictionary<Id<MediaItem>, UserLayerSnapshot> { [bed.Source.Ids[0]] = new([], [], [], []) });
        Dispatcher.UIThread.RunJobs();

        Assert.True(menu.IsApplicable);
        Assert.False(bed.Panel.IsBulk);
        Assert.False(shortcut.IsApplicable);

        bed.Select(5, SelectionGesture.Range);
        bed.Wait(bed.Panel.BulkEditor.Loading);

        Assert.True(bed.Panel.IsBulk);
        Assert.True(menu.IsApplicable);
        Assert.True(shortcut.IsApplicable);
    });

    [Fact]
    public Task Sections_AreKeptInTheShellLayout() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 3);
        var changed = new List<string?>();
        bed.Panel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        bed.Panel.SelectedTab = 1;
        bed.Panel.TogglePreviewCommand.Execute(null);
        bed.Panel.PreviewHeight = 5_000;

        Assert.Equal((DetailsTab.Technical, true, ShellLayout.MaxPreviewHeight), (bed.Layout.DetailsTab, bed.Layout.IsDetailsPreviewCollapsed, bed.Layout.DetailsPreviewHeight));
        Assert.Equal([nameof(DetailsPanelViewModel.SelectedTab), nameof(DetailsPanelViewModel.IsPreviewExpanded), nameof(DetailsPanelViewModel.PreviewHeight)], changed);
    });

    [Fact]
    public Task View_TakesTheFocus_ShowsTheTabs_AndTheZoomButtonsSwitchBetweenFitAnd100Percent() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 3);
        bed.Panel.ScreenPixels = 100;
        bed.Select(1, SelectionGesture.Replace);

        // Enter in the grid before the view exists: the preview takes the focus once it's shown.
        bed.Wait(bed.Panel.OpenAsync(bed.Source.Ids[1]));
        var view = new DetailsPanelView { DataContext = bed.Panel };
        var window = new Window { Width = 320, Height = 800, Content = view };
        window.Show();
        bed.Settle();
        Dispatcher.UIThread.RunJobs();

        var preview = view.GetVisualDescendants().OfType<ZoomImage>().Single();
        Assert.True(preview.IsFocused);
        Assert.False(bed.Panel.IsFocusPending);
        Assert.True(preview.Zoom < 1);
        view.FindControl<Button>("ActualSizeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, preview.Zoom, 6);
        view.FindControl<Button>("FitButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(preview.Zoom < 1);

        // The next item, as large as this one, starts fitted.
        view.FindControl<Button>("ActualSizeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bed.Select(2, SelectionGesture.Replace);
        Assert.True(preview.Zoom < 1);

        var tabs = view.GetVisualDescendants().OfType<TabControl>().Single();
        Assert.Equal(4, tabs.ItemCount);
        Assert.False(((TabItem)tabs.Items[3]!).IsVisible);
        Assert.False(((TabItem)tabs.Items[2]!).IsVisible);
        tabs.SelectedIndex = 1;
        Assert.Equal(DetailsTab.Technical, bed.Layout.DetailsTab);
        window.Close();
    });

    [Theory]
    [InlineData(UnsavedChangesChoice.Stay, 2, true, 0)]
    [InlineData(UnsavedChangesChoice.Discard, 5, false, 0)]
    [InlineData(UnsavedChangesChoice.Save, 5, false, 1)]
    public Task SelectingAnotherItem_WithStagedChanges_AsksFirst_AndFollowsTheAnswer(UnsavedChangesChoice choice, int shownIndex, bool stillDirty, int saves) => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 10);
        bed.Select(2, SelectionGesture.Replace);
        bed.Panel.Editor.Descriptive[0].Text = "Edited";
        var prompts = new List<string>();
        bed.Guard.Ask = prompt =>
        {
            prompts.Add(prompt.Message);
            return Task.FromResult(choice);
        };

        bed.Select(5, SelectionGesture.Replace);

        Assert.Equal(["You have unsaved changes to \"IMG_2.png\". Save them before you go on?"], prompts);
        Assert.Equal(bed.Source.Ids[shownIndex], bed.Panel.Item?.Id);
        Assert.Equal(stillDirty, bed.Panel.Editor.IsDirty);
        Assert.Equal(saves, bed.Saved.Count);
    });

    [Fact]
    public Task SelectingAnotherItem_WithoutStagedChanges_OrClickingTheSameItem_AsksNothing() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 10);
        var asked = 0;
        bed.Guard.Ask = _ =>
        {
            asked++;
            return Task.FromResult(UnsavedChangesChoice.Stay);
        };
        bed.Select(2, SelectionGesture.Replace);
        bed.Select(3, SelectionGesture.Replace);
        bed.Panel.Editor.Descriptive[0].Text = "Edited";

        bed.Select(3, SelectionGesture.Replace);

        Assert.Equal(0, asked);
        Assert.Equal(bed.Source.Ids[3], bed.Panel.Item?.Id);
    });

    [Fact]
    public Task SelectionMovingOnItsOwn_WithStagedChanges_KeepsTheItem_UntilTheChangesAreDropped() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 10);
        bed.Select(2, SelectionGesture.Replace);
        bed.Panel.Editor.Descriptive[0].Text = "Edited";

        bed.Selection.Clear();
        bed.Settle();

        Assert.Equal(bed.Source.Ids[2], bed.Panel.Item?.Id);
        Assert.True(bed.Panel.IsPinned);
        Assert.Equal("Edited", bed.Panel.Editor.Descriptive[0].Text);
        Assert.NotNull(bed.Panel.Editor.Notice);

        bed.Panel.Editor.Cancel();
        bed.Settle();

        Assert.False(bed.Panel.IsPinned);
        Assert.Null(bed.Panel.Item);
        Assert.Null(bed.Panel.Editor.Notice);
    });

    [Theory]
    [InlineData(UnsavedChangesChoice.Stay, true)]
    [InlineData(UnsavedChangesChoice.Discard, false)]
    public Task CollapsingThePanel_WithStagedChanges_AsksFirst_AndOnlyClosesWhenTheUserGoesOn(UnsavedChangesChoice choice, bool stillExpanded) => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 3);
        bed.Select(1, SelectionGesture.Replace);
        bed.Panel.Editor.Descriptive[0].Text = "Edited";
        var asked = 0;
        bed.Guard.Ask = _ =>
        {
            asked++;
            return Task.FromResult(choice);
        };

        bed.Layout.Details.Collapse();
        Pump.Until(() => asked > 0 && bed.Layout.Details.IsExpanded == stillExpanded);

        Assert.Equal(1, asked);
        Assert.Equal(stillExpanded, bed.Layout.Details.IsExpanded);
        Assert.Equal(!stillExpanded, bed.Layout.Details.IsCollapsed);
    });

    [Fact]
    public Task CollapsingThePanel_WithoutStagedChanges_AsksNothing() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 3);
        bed.Select(1, SelectionGesture.Replace);
        bed.Guard.Ask = _ => throw new InvalidOperationException("No prompt expected.");

        bed.Layout.Details.Collapse();

        Assert.True(bed.Layout.Details.IsCollapsed);
    });

    [Fact]
    public Task Reload_WithStagedChanges_KeepsThem_AndNamesAnOverlappingFieldInTheNotice() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 3);
        bed.Select(1, SelectionGesture.Replace);
        bed.Panel.Editor.Descriptive[0].Text = "Edited";

        bed.Panel.Reload([bed.Source.Ids[1]], new HashSet<DescriptiveField> { DescriptiveField.Title }, tagsChanged: false);
        bed.Settle();
        Pump.Until(() => bed.Panel.Editor.Notice is not null);

        Assert.Equal("Edited", bed.Panel.Editor.Descriptive[0].Text);
        Assert.True(bed.Panel.Editor.IsDirty);
        Assert.Contains("changed elsewhere", bed.Panel.Editor.Notice);
    });

    private string CopySample(string name)
    {
        var path = temp.Combine(name);
        File.Copy(Path.Combine(SampleMedia.Directory, name), path, overwrite: true);
        return path;
    }

    private string WriteImage(string name, int width, int height)
    {
        var path = temp.Combine(name);
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Teal);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    [Fact]
    public Task SelectingSeveralItems_SwitchesToBulkMode_AndOneItemSwitchesBack() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 10);
        bed.Select(2, SelectionGesture.Replace);
        Assert.False(bed.Panel.IsBulk);

        bed.Select(4, SelectionGesture.Toggle);
        bed.Select(5, SelectionGesture.Toggle);

        Assert.True(bed.Panel.IsBulk);
        Assert.Equal("3 items selected", bed.Panel.Title);
        Assert.Null(bed.Panel.Subtitle);
        Assert.Equal(3, bed.Panel.BulkEditor.ItemIds.Count);
        Assert.Equal([bed.Source.Ids[2], bed.Source.Ids[4], bed.Source.Ids[5]], bed.BulkQueries[^1].ItemIds.OrderBy(id => bed.Source.Ids.ToList().IndexOf(id)));

        bed.Select(2, SelectionGesture.Replace);

        Assert.False(bed.Panel.IsBulk);
        Assert.Equal(0, bed.Panel.BulkEditor.ItemCount);
    });

    [Theory]
    [InlineData(UnsavedChangesChoice.Stay, true, 3)]
    [InlineData(UnsavedChangesChoice.Discard, false, 1)]
    public Task ChangingTheSelection_WithStagedBulkChanges_AsksFirst_AndFollowsTheAnswer(UnsavedChangesChoice choice, bool stillBulk, int selectedAfter) => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 10);
        bed.Select(2, SelectionGesture.Replace);
        bed.Select(3, SelectionGesture.Toggle);
        bed.Select(4, SelectionGesture.Toggle);
        bed.Panel.BulkEditor.AddTag("trip");
        var prompts = new List<string>();
        bed.Guard.Ask = prompt =>
        {
            prompts.Add(prompt.Message);
            return Task.FromResult(choice);
        };

        bed.Select(7, SelectionGesture.Replace);

        Assert.Equal(["You have unsaved changes to \"3 items selected\". Save them before you go on?"], prompts);
        Assert.Equal(stillBulk, bed.Panel.IsBulk);
        Assert.Equal(selectedAfter, bed.Selection.Count);
        Assert.Equal(stillBulk, bed.Panel.BulkEditor.IsDirty);
    });

    [Fact]
    public Task TheSelectionMovingOnItsOwn_WithStagedBulkChanges_KeepsThemAndTheirItems() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 10);
        bed.Select(2, SelectionGesture.Replace);
        bed.Select(3, SelectionGesture.Toggle);
        bed.Panel.BulkEditor.AddTag("trip");
        var items = bed.Panel.BulkEditor.ItemIds;
        bed.Guard.Ask = _ => throw new InvalidOperationException("No prompt expected.");

        // A change that no gesture of the user caused, e.g. a filter removing the items from the results.
        bed.Selection.Reset(10);
        bed.Settle();

        Assert.True(bed.Panel.IsPinned);
        Assert.True(bed.Panel.IsBulk);
        Assert.Same(items, bed.Panel.BulkEditor.ItemIds);
        Assert.True(bed.Panel.BulkEditor.IsDirty);
        Assert.NotNull(bed.Panel.BulkEditor.Notice);
    });

    [Fact]
    public void ARestore_WithStagedBulkChanges_AsksFirst_AndDiscardsOrSavesThem()
    {
        var sender = new History.HistorySender();
        sender.Entries.Add(History.HistoryTestData.Entry(
            Domain.Metadata.History.MetadataOperationKind.Edit,
            History.HistoryTestData.Tag("trip", new(Domain.Metadata.History.MetadataChangeSource.AI, null), new(Domain.Metadata.History.MetadataChangeSource.Edited, null))));
        var history = new HistoryTabViewModel(sender, TestLocalizer.EnUs());
        var bed = new Bed(this, 5, history: history);
        bed.Select(0, SelectionGesture.Replace);
        bed.Select(1, SelectionGesture.Toggle);
        bed.Panel.SelectedTab = (int)DetailsTab.History;
        bed.Settle();
        bed.Wait(history.Loading);
        bed.Panel.BulkEditor.AddTag("sea");

        _ = history.AskAsync(history.Changes[0], Infrastructure.Abstractions.History.HistoryRestoreTarget.All);

        Assert.True(history.Popup!.IsUnsaved);
        Assert.Equal("You have unsaved changes to 2 selected items.", history.Popup.Title);
        history.Popup.DiscardCommand.Execute(null);
        bed.Wait(history.Restoring);
        Assert.False(bed.Panel.BulkEditor.IsDirty);
        Assert.Empty(bed.Saved);

        bed.Panel.BulkEditor.AddTag("sea");
        _ = history.AskAsync(history.Changes[0], Infrastructure.Abstractions.History.HistoryRestoreTarget.All);
        history.Popup!.SaveCommand.Execute(null);
        bed.Wait(history.Restoring);

        Assert.False(bed.Panel.BulkEditor.IsDirty);
        Assert.Single(bed.Saved);
    }

    [Fact]
    public void TheHistoryTab_ReadsOnceOpened_AndSaysWhoseHistorySeveralSelectedItemsShow()
    {
        var sender = new History.HistorySender();
        var history = new HistoryTabViewModel(sender, TestLocalizer.EnUs());
        var bed = new Bed(this, 5, history: history);
        bed.Select(0, SelectionGesture.Replace);
        bed.Settle();
        Assert.Equal(0, sender.Reads);

        bed.Panel.SelectedTab = (int)DetailsTab.History;
        bed.Wait(history.Loading);

        Assert.Equal(1, sender.Reads);
        Assert.False(history.HasShowing);

        bed.Select(2, SelectionGesture.Range);
        bed.Settle();
        bed.Wait(history.Loading);

        Assert.True(history.HasShowing);
        Assert.StartsWith("Showing ", history.Showing);
    }

    [Fact]
    public Task KeyframeStrip_WithAThousandKeyframes_BuildsAndLoadsOnlyWhatShows() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 1, withStrip: true) { Type = MediaType.Video, KeyframeCount = 1000 };
        var view = new DetailsPanelView { DataContext = bed.Panel };
        var window = new Window { Width = 400, Height = 800, Content = view };
        window.Show();
        bed.Settle();
        bed.Select(0, SelectionGesture.Replace);
        var strip = bed.Strip!;
        Pump.Until(() => strip.HasKeyframes && strip.Keyframes[0].Picture is not null);

        List<KeyframeViewModel> Built() => [.. view.GetVisualDescendants().OfType<Button>()
            .Where(button => button.Classes.Contains("KeyframeButton") && button.IsEffectivelyVisible)
            .Select(button => (KeyframeViewModel)button.DataContext!)];

        Assert.InRange(Built().Count, 1, 20);
        Assert.Null(strip.Keyframes[500].Picture);
        Assert.InRange(strip.Keyframes.Count(keyframe => keyframe.Picture is not null), 1, 20);

        var scroller = view.FindControl<ItemsControl>("KeyframeItems")!.FindAncestorOfType<ScrollViewer>()!;
        scroller.Offset = new Vector(scroller.Extent.Width, 0);
        Dispatcher.UIThread.RunJobs();
        Pump.Until(() => strip.Keyframes[999].Picture is not null);

        Assert.Contains(strip.Keyframes[999], Built());
        Assert.Null(strip.Keyframes[0].Picture);
        Assert.InRange(strip.Keyframes.Count(keyframe => keyframe.Picture is not null), 1, 20);
        window.Close();
    });

    [Fact]
    public Task KeyframeStrip_Keys_OneTabStop_AndArrowsReachEveryFrame() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(this, 1, withStrip: true) { Type = MediaType.Video, KeyframeCount = 100 };
        var view = new DetailsPanelView { DataContext = bed.Panel };
        var window = new Window { Width = 400, Height = 800, Content = view };
        window.Show();
        bed.Settle();
        bed.Select(0, SelectionGesture.Replace);
        Pump.Until(() => bed.Strip!.HasKeyframes);
        Dispatcher.UIThread.RunJobs();
        view.GetVisualDescendants().OfType<Button>().First(button => button.Classes.Contains("KeyframeButton")).Focus(NavigationMethod.Tab);

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            Dispatcher.UIThread.RunJobs();
        }

        int? Focused() => (window.FocusManager!.GetFocusedElement() as Button)?.DataContext is KeyframeViewModel keyframe ? keyframe.Index : null;

        for (var index = 1; index <= 30; index++)
        {
            Press(Key.Right, PhysicalKey.ArrowRight);
            Assert.Equal(index, Focused());
        }

        for (var index = 29; index >= 5; index--)
        {
            Press(Key.Left, PhysicalKey.ArrowLeft);
            Assert.Equal(index, Focused());
        }

        Press(Key.End, PhysicalKey.End);
        Assert.Equal(99, Focused());
        Press(Key.Right, PhysicalKey.ArrowRight);
        Assert.Equal(99, Focused());
        Press(Key.Home, PhysicalKey.Home);
        Assert.Equal(0, Focused());
        Press(Key.Right, PhysicalKey.ArrowRight);

        // One Tab leaves the strip, and Shift+Tab comes back to the same frame.
        Press(Key.Tab, PhysicalKey.Tab);
        Assert.Null(Focused());
        Press(Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Equal(1, Focused());
        window.Close();
    });

    /// <summary>
    /// A selection over fake results, with the panel and fakes for the details, files and thumbnails.
    /// </summary>
    private sealed class Bed : ISender
    {
        private readonly DetailsPanelTests test;
        private readonly string original;
        private readonly string corrupt;

        public Bed(DetailsPanelTests test, int count, bool withStrip = false, bool withVideo = false, IRunComparisonHost? runComparison = null, bool withTranscript = false, HistoryTabViewModel? history = null, VideoPlayerKind? player = null)
        {
            this.test = test;
            original = test.WriteImage("original.png", 400, 300);
            corrupt = test.temp.Combine("corrupt.png");
            File.WriteAllBytes(corrupt, [1, 2, 3, 4]);
            Source = new FakeResultSource(count);
            Selection = new SelectionModel(() => Source);
            Selection.KnownId = index => index >= 0 && index < Source.Ids.Count ? Source.Ids[index] : null;
            Selection.Reset(count);
            var thumbnails = new FakeThumbnailCache();
            foreach (var id in Source.Ids)
            {
                thumbnails.Files[(id, ThumbnailSize.Large)] = test.WriteImage($"thumb-{id}.png", 64, 48);
            }

            var loader = new ThumbnailLoader(new FakeBrowserSession(), thumbnails, new ThumbnailBitmapCache());
            Registry = new CommandRegistry([new MetadataEditorCommands(Selection, () => Panel!)], Localizer.Current, new FakeCapabilityGate());
            var picture = test.WriteImage("keyframe.png", 192, 108);
            var pictures = new KeyframePictureLoader(new FakeBrowserSession(), new OnePictureKeyframes(picture), new ThumbnailBitmapCache());
            Strip = withStrip ? new KeyframeStripViewModel(this, pictures, Clipboard, Localizer.Current) : null;
            Video = withVideo ? new VideoPlayerViewModel(Players, null, null, Layout, Localizer.Current) : null;
            if (player is { } kind)
            {
                PlayerSettings.SetValue(KnownSettings.VideoPlayer, kind);
                ExternalPlayers.Install(kind, @"C:\player.exe");
            }

            Launcher = player is null
                ? null
                : new VideoPlayerLauncher(Localizer.Current, PlayerSettings, ExternalPlayers, Platform, Clipboard);
            Panel = new DetailsPanelViewModel(
                Selection, this, Regions, Layout, new PreviewLoader(loader, new FakeFiles(), Decoder), Registry, Localizer.Current, () => throw new NotSupportedException(), guard: Guard, undoStore: Undo, video: Video, strip: Strip, folderStatus: FolderStatus, ejects: Ejects, runComparison: runComparison, results: Source, transcript: withTranscript ? new TranscriptTabViewModel(this, Localizer.Current) : null, history: history, player: Launcher, settingsStore: PlayerSettings);
            Selection.ConfirmChange = Guard.ConfirmLeaveAsync;
        }

        public InMemorySettingsStore PlayerSettings { get; } = new();

        public FakeExternalPlayers ExternalPlayers { get; } = new();

        public OpeningPlatform Platform { get; } = new();

        public FakeTextClipboard Clipboard { get; } = new();

        public VideoPlayerLauncher? Launcher { get; }

        public UnsavedChangesGuard Guard { get; } = new(Localizer.Current);

        public List<EditMetadataCommand> Saved { get; } = [];

        public List<GetBulkMetadataQuery> BulkQueries { get; } = [];

        public BulkMetadataView BulkView { get; set; } = BulkMetadataView.Empty;

        public CommandRegistry Registry { get; }

        public BulkUndoStore Undo { get; } = new();

        public FakeResultSource Source { get; }

        public SelectionModel Selection { get; }

        public ShellRegions Regions { get; } = new();

        public ShellLayout Layout { get; } = new();

        public CountingDecoder Decoder { get; } = new();

        public DetailsPanelViewModel Panel { get; }

        public ItemAvailability Availability { get; set; }

        public bool HasPreviousRun { get; set; }

        public KeyframeStripViewModel? Strip { get; }

        public int? KeyframeCount { get; set; }

        public FolderStatusChanges FolderStatus { get; } = new();

        public FakeEjectNotifications Ejects { get; } = new();

        public FakePreviewPlayerFactory Players { get; } = new();

        public VideoPlayerViewModel? Video { get; }

        public MediaType? Type { get; set; }

        public string? VolumeLabel { get; set; }

        public bool Corrupt { get; set; }

        public string? AnimatedFile { get; set; }

        public bool WithoutTechnical { get; set; }

        public string? ItemTitle { get; set; }

        public void Select(int index, SelectionGesture gesture)
        {
            Wait(Selection.ApplyAsync(index, gesture));
            Settle();
        }

        public void Settle() => Wait(Panel.Loading);

        public void Wait(Task task) => Pump.Until(() => task.IsCompleted);

        private static ItemTranscriptView SpeechTranscript()
        {
            var id = Id<MediaItem>.New();
            var run = AnalysisRun.Start(id, AnalyzerKeys.Transcript, ModelRegistration.Create("local", "whisper", "1", null, null, DateTimeOffset.UnixEpoch), null, DateTimeOffset.UnixEpoch);
            var transcript = ItemTranscript.For(run, TranscriptKind.Speech, "en", [.. new[] { 0, 14, 30 }.Select(seconds => (TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(seconds + 4), $"Line at {seconds}"))], DateTimeOffset.UnixEpoch);
            return new ItemTranscriptView(TranscriptTabState.Transcript, transcript);
        }

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is GetItemMetadataQuery metadata)
            {
                return Task.FromResult((TResponse)(object)(HasPreviousRun ? ItemMetadataView.From(new ItemMetadata(metadata.ItemId)) with { HasPreviousRun = true } : null)!);
            }

            if (request is ResolveItemSelectionQuery)
            {
                return Task.FromResult((TResponse)(object)(IReadOnlyList<Id<MediaItem>>)[.. Source.Ids.Where(Selection.IsSelected)]);
            }

            if (request is GetBulkMetadataQuery bulk)
            {
                BulkQueries.Add(bulk);
                return Task.FromResult((TResponse)(object)BulkView);
            }

            if (request is GetItemTranscriptQuery)
            {
                return Task.FromResult((TResponse)(object)SpeechTranscript());
            }

            if (request is GetItemKeyframesQuery)
            {
                IReadOnlyList<KeyframeMarker> markers = KeyframeCount is null
                    ? [new KeyframeMarker(Id<Keyframe>.New(), 0, TimeSpan.FromSeconds(157))]
                    : [.. Enumerable.Range(0, KeyframeCount.Value).Select(index => new KeyframeMarker(Id<Keyframe>.New(), index, TimeSpan.FromSeconds(5 * index)))];
                return Task.FromResult((TResponse)(object)markers);
            }

            if (request is EditMetadataCommand edit)
            {
                Saved.Add(edit);
                return Task.FromResult((TResponse)(object)new EditMetadataResult([.. edit.ItemIds], null));
            }

            var query = Assert.IsType<GetItemDetailsQuery>(request);
            var index = Source.Ids.ToList().IndexOf(query.ItemId);
            var path = AnimatedFile ?? (Corrupt ? corrupt : original);
            var location = new ItemLocation(
                query.ItemId, new FileLocation(new FolderHandle(test.temp.Path, "Photos"), Path.GetFileName(path)), path, "Photos", Availability, VolumeLabel);
            var technical = new TechnicalMetadata
            {
                ItemId = query.ItemId,
                Width = 400,
                Height = 300,
                Orientation = ImageOrientation.Rotate90,
                ExtractedAt = DateTimeOffset.UnixEpoch,
            };
            var details = new ItemDetails(
                query.ItemId, $"IMG_{index}.png", "png", Type ?? (AnimatedFile is null ? MediaType.Image : MediaType.AnimatedImage), 1000, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, MediaItemStatus.Indexed, null, location, WithoutTechnical ? null : technical, ItemTitle, null, []);
            return Task.FromResult((TResponse)(object)details);
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default)
            where TRequest : IRequest => throw new NotSupportedException();

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class RecordingComparisonHost : IRunComparisonHost
    {
        public List<Id<MediaItem>> Shown { get; } = [];

        public void ShowRunComparison(Id<MediaItem> itemId) => Shown.Add(itemId);
    }

    /// <summary>
    /// Decodes with Skia, counting the decodes of screen-sized previews.
    /// </summary>
    private sealed class CountingDecoder : IPreviewDecoder
    {
        private readonly SkiaPreviewDecoder inner = new(new ImageConverter([new TiffImageDecoder(), new HeicImageDecoder(new NoPlatformImageCodec())]));

        public int Decodes { get; private set; }

        public Task<DecodedImage> DecodeAsync(MediaContent content, int? maxLongestEdge, CancellationToken cancellationToken)
        {
            if (maxLongestEdge is not null)
            {
                Decodes++;
            }

            return inner.DecodeAsync(content, maxLongestEdge, cancellationToken);
        }
    }

    /// <summary>
    /// Files are read from their full paths, so the file source isn't used.
    /// </summary>
    private sealed class FakeFiles : IMediaFileSource
    {
        public Task<Stream> OpenReadAsync(FileLocation file, CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream>(File.OpenRead(Path.Combine(file.Folder.Id, file.RelativePath)));

        public IAsyncEnumerable<MediaFileStat> EnumerateFilesAsync(FolderHandle folder, string relativeDirectory = "", CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<FolderScanEntry> ScanAsync(FolderHandle folder, FolderScanOptions options, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<MediaFileStat?> GetStatAsync(FileLocation file, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> IsAvailableAsync(FolderHandle folder, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public string? GetPathInside(FolderHandle folder, FolderHandle parent) => throw new NotSupportedException();
    }

    private sealed class OnePictureKeyframes(string path) : IKeyframeThumbnails
    {
        public Task StoreAsync(LibraryLayout library, Id<MediaItem> itemId, IReadOnlyList<SampledFrame> frames, CancellationToken cancellationToken) => throw new NotSupportedException();

        public string? Find(LibraryLayout library, Id<MediaItem> itemId, int index) => path;
    }
}
