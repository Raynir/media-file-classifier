using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;

namespace MediaFileClassifier.Ui.Tests.Setup;

/// <summary>
/// A capability service whose video analysis flag says whether FFmpeg was found.
/// </summary>
internal sealed class FakeFfmpegCapabilities : ICapabilityService
{
    private readonly CapabilityFlag flag = new(KnownCapabilities.VideoAnalysis);

    // Other capabilities that a test has set; one it hasn't set reads as FFmpeg's.
    private readonly Dictionary<string, CapabilityFlag> others = [];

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

    public CapabilityFlag Get(CapabilityDefinition capability) => others.GetValueOrDefault(capability.Id, flag);

    public void SetAvailable(CapabilityDefinition capability) => ForChange(capability).MarkAvailable();

    public void SetUnavailable(CapabilityDefinition capability, CapabilityReason reason) => ForChange(capability).MarkUnavailable(reason);

    public Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    private CapabilityFlag ForChange(CapabilityDefinition capability)
    {
        if (capability.Id == KnownCapabilities.VideoAnalysis.Id)
        {
            return flag;
        }

        if (!others.TryGetValue(capability.Id, out var other))
        {
            others[capability.Id] = other = new CapabilityFlag(capability);
        }

        return other;
    }
}
