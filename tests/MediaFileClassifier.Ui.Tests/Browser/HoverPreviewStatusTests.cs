using MediaFileClassifier.Testing.Platform;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Browser.Previews;
using MediaFileClassifier.Ui.Platform;

namespace MediaFileClassifier.Ui.Tests.Browser;

// E14-S09-T03 (MFC-502): the setting's row says when Windows' animation effects stop the previews.
public sealed class HoverPreviewStatusTests
{
    [Fact]
    public async Task TheRowSaysSo_OnlyWhileWindowsAnimationsAreOff()
    {
        var animations = new FakeAnimationSettings();
        var links = new Links();
        var status = new HoverPreviewStatus(TestLocalizer.EnUs(), links, animations);
        var changes = 0;
        status.Changed += (_, _) => changes++;

        Assert.Equal(BrowserSettings.HoverPreviews, status.Setting);
        Assert.Null(status.Text);
        Assert.Null(status.LinkLabel);

        animations.AreAnimationsEnabled = false;

        Assert.Equal(1, changes);
        Assert.True(status.CanChange);
        Assert.Equal("Off now, because animation effects are turned off in Windows.", status.Text);
        Assert.Equal("Open Windows settings", status.LinkLabel);

        await status.OpenLinkAsync();

        Assert.Equal("ms-settings:easeofaccess-visualeffects", Assert.Single(links.Opened).OriginalString);
    }

    private sealed class Links : ILinkLauncher
    {
        public List<Uri> Opened { get; } = [];

        public Task<bool> OpenAsync(Uri address)
        {
            Opened.Add(address);
            return Task.FromResult(true);
        }
    }
}
