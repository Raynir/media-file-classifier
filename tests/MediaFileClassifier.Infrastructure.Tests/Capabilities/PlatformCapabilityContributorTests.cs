using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Capabilities;
using MediaFileClassifier.Infrastructure.Tests.TestSupport;
using MediaFileClassifier.Testing.Platform;
using MediaFileClassifier.Testing.Timing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Capabilities;

/// <summary>
/// Tests for <see cref="PlatformCapabilityContributor"/>, one per platform flag.
/// </summary>
public sealed class PlatformCapabilityContributorTests
{
    [Fact]
    public async Task RevealInFileExplorer_PlatformWithFileExplorer_IsAvailable()
    {
        var flag = await RefreshAsync(new FakePlatformServices { CanRevealInFileExplorer = true });

        Assert.True(flag.IsAvailable);
    }

    [Fact]
    public async Task RevealInFileExplorer_PlatformWithoutFileExplorer_IsUnavailableWithReason()
    {
        var flag = await RefreshAsync(new FakePlatformServices { CanRevealInFileExplorer = false });

        Assert.False(flag.IsAvailable);
        Assert.Equal(CapabilityReasons.NoFileExplorerOnPlatform(), flag.Reason);
    }

    [Fact]
    public async Task PowerActivityAndFullScreen_HeadThatReportsThem_AreAvailable()
    {
        var services = new ServiceCollection()
            .AddSingleton<IPowerStatus>(new FakePowerStatus())
            .AddSingleton<IUserActivityMonitor>(new FakeUserActivityMonitor(new ManualClock()))
            .AddSingleton<IFullScreenMonitor>(new FakeFullScreenMonitor());

        Assert.True((await RefreshAsync(new FakePlatformServices(), KnownCapabilities.PowerStatus, services)).IsAvailable);
        Assert.True((await RefreshAsync(new FakePlatformServices(), KnownCapabilities.UserActivity, services)).IsAvailable);
        Assert.True((await RefreshAsync(new FakePlatformServices(), KnownCapabilities.FullScreen, services)).IsAvailable);
    }

    [Fact]
    public async Task PowerActivityAndFullScreen_HeadWithoutThem_AreUnavailableWithReason()
    {
        foreach (var capability in new[] { KnownCapabilities.PowerStatus, KnownCapabilities.UserActivity, KnownCapabilities.FullScreen })
        {
            var flag = await RefreshAsync(new FakePlatformServices(), capability);

            Assert.False(flag.IsAvailable);
            Assert.Equal(CapabilityReasons.NotReportedByPlatform(), flag.Reason);
        }
    }

    private static Task<CapabilityFlag> RefreshAsync(IPlatformServices platform) =>
        RefreshAsync(platform, KnownCapabilities.RevealInFileExplorer);

    private static async Task<CapabilityFlag> RefreshAsync(IPlatformServices platform, CapabilityDefinition capability, IServiceCollection? services = null)
    {
        await using var provider = (services ?? new ServiceCollection())
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .AddSingleton(platform)
            .AddInfrastructure()
            .BuildServiceProvider();
        var capabilities = provider.GetRequiredService<ICapabilityService>();

        await capabilities.RefreshAsync(TestContext.Current.CancellationToken);

        return capabilities.Get(capability);
    }
}
