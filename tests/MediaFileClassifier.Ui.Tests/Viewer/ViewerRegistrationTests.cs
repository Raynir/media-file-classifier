using MediaFileClassifier.Ui.ViewModels.Viewer;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Viewer;

public sealed class ViewerRegistrationTests
{
    [Fact]
    public async Task TheViewerOfTheApp_CanOpenInAPlayer()
    {
        // The viewer is built by hand, so a forgotten argument only shows here.
        await using var services = TestServices.Build(fullStack: true);

        await TestApp.RunAsync(() => Assert.NotNull(services.Services.GetRequiredService<ViewerViewModel>().PlayerMenuText));
    }
}
