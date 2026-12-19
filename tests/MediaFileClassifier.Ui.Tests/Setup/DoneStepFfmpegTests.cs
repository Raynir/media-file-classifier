using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.Ui.ViewModels.Setup;

namespace MediaFileClassifier.Ui.Tests.Setup;

/// <summary>
/// Tests for the FFmpeg notice on the wizard's Done step (MFC-1166).
/// </summary>
public sealed class DoneStepFfmpegTests
{
    private readonly FakeFolderLauncher launcher = new();
    private readonly IAppPaths paths = new FakeAppPaths();

    [Fact]
    public void Summarize_FfmpegMissing_ShowsTheNoticeWithTheAppDataFolder()
    {
        var done = Create(available: false);

        done.Summarize([done]);

        Assert.True(done.IsFfmpegMissing);
        Assert.Equal("Videos need FFmpeg for previews and analysis", done.FfmpegTitle);
        Assert.Contains("winget install --id Gyan.FFmpeg.Essentials", done.FfmpegHowTo);
        Assert.Equal(paths.FfmpegDirectory, done.FfmpegFolder);
        Assert.Equal("Open FFmpeg folder", done.OpenFfmpegFolderLabel);
    }

    [Fact]
    public void Summarize_FfmpegFound_OrNoCapabilityInfo_ShowsNoNotice()
    {
        var found = Create(available: true);
        found.Summarize([found]);
        var unknown = new DoneStepViewModel(TestLocalizer.EnUs());
        unknown.Summarize([unknown]);

        Assert.False(found.IsFfmpegMissing);
        Assert.False(unknown.IsFfmpegMissing);
    }

    [Fact]
    public async Task OpenFfmpegFolderCommand_OpensTheAppDataFfmpegFolder()
    {
        var done = Create(available: false);
        done.Summarize([done]);

        await done.OpenFfmpegFolderCommand.ExecuteAsync(null);

        Assert.Equal([paths.FfmpegDirectory], launcher.Opened);
    }

    private DoneStepViewModel Create(bool available)
    {
        var service = new FakeFfmpegCapabilities(available);
        return new DoneStepViewModel(TestLocalizer.EnUs(), null, service, paths, launcher);
    }
}
