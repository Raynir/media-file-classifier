using Avalonia;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Guide;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Guide;

public sealed class GuidePresenterTests
{
    private static readonly PixelRect[] Screens = [new(0, 0, 1920, 1040)];

    [Fact]
    public void TheFirstTime_TheWindowIsCenteredOnTheApp()
    {
        var placement = GuidePresenter.Place(null, new Size(960, 640), (new PixelPoint(200, 100), new Size(1200, 800)), 1, Screens);

        Assert.Equal(new WindowPlacement(320, 180, 960, 640, false), placement);
    }

    [Fact]
    public void ARememberedPlace_IsUsedWhileItIsOnAScreen_AndCenteredOtherwise()
    {
        var saved = new WindowPlacement(100, 50, 700, 500, false);
        var main = (new PixelPoint(0, 0), new Size(1200, 800));

        Assert.Equal(saved, GuidePresenter.Place(saved, new Size(960, 640), main, 1, Screens));
        Assert.Equal(
            new WindowPlacement(250, 150, 700, 500, false),
            GuidePresenter.Place(saved with { X = 3000 }, new Size(960, 640), main, 1, Screens));
    }

    [Fact]
    public async Task HelpGuide_IsFirstInTheHelpMenu_AndNeedsNoLibraryAndNoShortcut()
    {
        await using var app = TestServices.Build(fullStack: true);
        await TestApp.RunAsync(() =>
        {
            var registry = app.Services.GetRequiredService<CommandRegistry>();
            var guide = registry[GuideCommands.ShowGuide];
            guide.Refresh();

            Assert.Same(guide, registry.InGroup(CommandGroups.Help)[0]);
            Assert.True(guide.IsEnabled);
            Assert.Null(guide.GestureText);
            Assert.Equal("Guide", guide.PlainLabel);
        });
    }
}
