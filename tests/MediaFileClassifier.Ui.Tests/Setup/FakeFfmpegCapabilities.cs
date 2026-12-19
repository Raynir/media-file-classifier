using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;

namespace MediaFileClassifier.Ui.Tests.Setup;

/// <summary>
/// A capability service whose video analysis flag says whether FFmpeg was found.
/// </summary>
internal sealed class FakeFfmpegCapabilities : ICapabilityService
{
    private readonly CapabilityFlag flag = new(KnownCapabilities.VideoAnalysis);

    public FakeFfmpegCapabilities(bool available)
    {
        if (available)
        {
            flag.MarkAvailable();
        }
        else
        {
            flag.MarkUnavailable(CapabilityReasons.FfmpegMissing());
        }
    }

    public event EventHandler<CapabilityChangedEventArgs>? FlagChanged
    {
        add { }
        remove { }
    }

    public IReadOnlyList<CapabilityFlag> Flags => [flag];

    public CapabilityFlag Get(CapabilityDefinition capability) => flag;

    public void SetAvailable(CapabilityDefinition capability) => flag.MarkAvailable();

    public void SetUnavailable(CapabilityDefinition capability, CapabilityReason reason) => flag.MarkUnavailable(reason);

    public Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
