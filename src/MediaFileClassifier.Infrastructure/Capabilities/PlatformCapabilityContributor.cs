using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;

namespace MediaFileClassifier.Infrastructure.Capabilities;

/// <summary>
/// Sets the flags that depend only on the platform.
/// </summary>
/// <param name="platform">The platform services.</param>
/// <param name="power">The power status.</param>
/// <param name="activity">The user activity.</param>
/// <param name="fullScreen">The full-screen detection.</param>
public sealed class PlatformCapabilityContributor(
    IPlatformServices platform,
    IPowerStatus power,
    IUserActivityMonitor activity,
    IFullScreenMonitor fullScreen) : ICapabilityContributor
{
    /// <inheritdoc />
    public Task ContributeAsync(ICapabilityService capabilities, CancellationToken cancellationToken)
    {
        Set(KnownCapabilities.RevealInFileExplorer, platform.CanRevealInFileExplorer, CapabilityReasons.NoFileExplorerOnPlatform());
        Set(KnownCapabilities.PowerStatus, power.IsAvailable, CapabilityReasons.NotReportedByPlatform());
        Set(KnownCapabilities.UserActivity, activity.IsAvailable, CapabilityReasons.NotReportedByPlatform());
        Set(KnownCapabilities.FullScreen, fullScreen.IsAvailable, CapabilityReasons.NotReportedByPlatform());
        return Task.CompletedTask;

        void Set(CapabilityDefinition capability, bool available, CapabilityReason reason)
        {
            if (available)
            {
                capabilities.SetAvailable(capability);
            }
            else
            {
                capabilities.SetUnavailable(capability, reason);
            }
        }
    }
}
