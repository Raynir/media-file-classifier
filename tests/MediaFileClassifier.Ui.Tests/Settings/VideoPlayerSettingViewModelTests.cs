using Avalonia.Controls;
using MediaFileClassifier.Infrastructure.Abstractions.Playback;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Playback;
using MediaFileClassifier.Ui.Tests.Playback;
using MediaFileClassifier.Ui.ViewModels.Settings;
using MediaFileClassifier.Ui.Views.Settings;

namespace MediaFileClassifier.Ui.Tests.Settings;

public sealed class VideoPlayerSettingViewModelTests
{
    private const string Vlc = @"C:\Program Files\VideoLAN\VLC\vlc.exe";

    private readonly InMemorySettingsStore store = new();
    private readonly FakeExternalPlayers players = new();

    [Fact]
    public Task TheList_SaysWhatIsNotFound_AndStartsOnTheDefaultApp() => TestApp.RunAsync(() =>
    {
        players.Install(VideoPlayerKind.Vlc, Vlc);

        var viewModel = Create();

        Assert.Equal(
            ["Windows default app (copies the time)", "VLC", "mpv (not found)", "MPC-HC (not found)", "Custom…"],
            viewModel.Options.Select(option => option.Label));
        Assert.Equal(VideoPlayerKind.Default, viewModel.Selected!.Kind);
        Assert.False(viewModel.CanTest);
        Assert.False(viewModel.IsCustom);
        Assert.False(viewModel.ShowsChooseProgram);
    });

    [Fact]
    public Task ChoosingAFoundPlayer_SavesItsProgram_AndAMissingOneAsksForIt() => TestApp.RunAsync(() =>
    {
        players.Install(VideoPlayerKind.Vlc, Vlc);
        var viewModel = Create();

        Choose(viewModel, VideoPlayerKind.Vlc);

        Assert.Equal((VideoPlayerKind.Vlc, Vlc), (store.Get(KnownSettings.VideoPlayer), store.Get(KnownSettings.VideoPlayerPath)));
        Assert.True(viewModel.ShowsFoundProgram);
        Assert.True(viewModel.CanTest);

        Choose(viewModel, VideoPlayerKind.Mpv);

        Assert.Equal(string.Empty, store.Get(KnownSettings.VideoPlayerPath));
        Assert.True(viewModel.ShowsChooseProgram);
        Assert.False(viewModel.ShowsFoundProgram);
    });

    [Fact]
    public Task Custom_AfterAPreset_StartsFromItsProgramAndArguments() => TestApp.RunAsync(() =>
    {
        players.Install(VideoPlayerKind.Vlc, Vlc);
        var viewModel = Create();
        Choose(viewModel, VideoPlayerKind.Vlc);

        Choose(viewModel, VideoPlayerKind.Custom);

        Assert.Equal(("VLC", Vlc, ExternalPlayerTemplate.Preset(VideoPlayerKind.Vlc)), (viewModel.Name, viewModel.Program, viewModel.Arguments));
        Assert.Equal(
            "Runs: vlc.exe --no-one-instance --start-time=84 \"D:\\Videos\\Example clip.mp4\"", viewModel.RunsText);
    });

    [Theory]
    [InlineData("--start={seconds}", "The arguments need {file}.")]
    [InlineData("{file} \"", "A quotation mark is missing.")]
    [InlineData("{file} {frame}", "\"{frame}\" isn't a placeholder. Use {file}, {seconds} or {time}.")]
    public Task BadArguments_SayWhy_AndAreNotSaved(string typed, string error) => TestApp.RunAsync(() =>
    {
        var viewModel = Create();
        Choose(viewModel, VideoPlayerKind.Custom);
        viewModel.Arguments = "{file} {seconds}";

        viewModel.Arguments = typed;

        Assert.Equal(error, viewModel.ArgumentsError);
        Assert.Equal("{file} {seconds}", store.Get(KnownSettings.VideoPlayerArguments));
        Assert.Equal(typed, viewModel.Arguments);
        Assert.Null(viewModel.RunsText);
    });

    [Fact]
    public Task ArgumentsWithoutATime_AreSavedWithANote() => TestApp.RunAsync(() =>
    {
        var viewModel = Create();
        Choose(viewModel, VideoPlayerKind.Custom);

        viewModel.Arguments = "{file}";

        Assert.Equal("{file}", store.Get(KnownSettings.VideoPlayerArguments));
        Assert.Null(viewModel.ArgumentsError);
        Assert.Equal("The video will open at the start: the arguments have no {seconds} or {time}.", viewModel.ArgumentsNote);
    });

    [Fact]
    public Task AProgramThatIsNotAnExe_IsNotSaved_AndQuotesAroundAPathAreDropped() => TestApp.RunAsync(() =>
    {
        var viewModel = Create();
        Choose(viewModel, VideoPlayerKind.Custom);
        viewModel.Program = "\"C:\\p.exe\"";

        viewModel.Program = @"C:\p.bat";

        Assert.Equal("Choose a program (.exe).", viewModel.ProgramError);
        Assert.Equal(@"C:\p.exe", store.Get(KnownSettings.VideoPlayerPath));
    });

    [Fact]
    public Task CustomFromTheDefaultApp_SaysTheArgumentsNeedTheFile() => TestApp.RunAsync(() =>
    {
        var viewModel = Create();

        Choose(viewModel, VideoPlayerKind.Custom);

        Assert.Equal("The arguments need {file}.", viewModel.ArgumentsError);
        viewModel.Arguments = "{file} {seconds}";
        Assert.Null(viewModel.ArgumentsError);
        viewModel.Arguments = string.Empty;
        Assert.Equal("The arguments need {file}.", viewModel.ArgumentsError);
        Assert.Equal("{file} {seconds}", store.Get(KnownSettings.VideoPlayerArguments));
    });

    [Fact]
    public Task AResetFromOutside_DropsTheErrors_AndReloadsTheFields() => TestApp.RunAsync(() =>
    {
        var viewModel = Create();
        Choose(viewModel, VideoPlayerKind.Custom);
        viewModel.Program = @"C:\p.bat";
        viewModel.Arguments = "{file} \"";

        store.Reset([KnownSettings.VideoPlayer, KnownSettings.VideoPlayerPath, KnownSettings.VideoPlayerName, KnownSettings.VideoPlayerArguments]);

        Assert.Equal(VideoPlayerKind.Default, viewModel.Selected!.Kind);
        Assert.Null(viewModel.ProgramError);
        Assert.Null(viewModel.ArgumentsError);
        Assert.Null(viewModel.TestError);
        Assert.Equal((string.Empty, string.Empty), (viewModel.Program, viewModel.Arguments));
    });

    [Fact]
    public Task TheView_LooksForThePlayersAgain_WhenItAttaches() => TestApp.RunAsync(() =>
    {
        var viewModel = Create();
        players.Install(VideoPlayerKind.Vlc, Vlc);
        var window = new Window { Content = new VideoPlayerSettingView { DataContext = viewModel } };

        window.Show();

        Assert.Equal("VLC", viewModel.Options.Single(option => option.Kind == VideoPlayerKind.Vlc).Label);
        window.Close();
    });

    [Fact]
    public Task TheView_ShowsTheCustomFields() => TestApp.RunAsync(() =>
    {
        var viewModel = Create();
        Choose(viewModel, VideoPlayerKind.Custom);
        var view = new VideoPlayerSettingView { DataContext = viewModel };
        var window = new Window { Content = view };
        window.Show();

        Assert.True(view.FindControl<StackPanel>("VideoPlayerCustom")!.IsEffectivelyVisible);
        Assert.Same(viewModel.Selected, view.FindControl<ComboBox>("VideoPlayerBox")!.SelectedItem);
        window.Close();
    });

    private static void Choose(VideoPlayerSettingViewModel viewModel, VideoPlayerKind kind) =>
        viewModel.Selected = viewModel.Options.Single(option => option.Kind == kind);

    private VideoPlayerSettingViewModel Create() =>
        new(store, Localizer.Current, new VideoPlayerLauncher(Localizer.Current, store, players), players);
}
