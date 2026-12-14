using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.NativeDependencies;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.NativeDependencies;

/// <summary>
/// Runs every native dependency probe, logs what it found, and disables the features whose dependencies are
/// missing or broken (E01-S08-T03). A feature that needs several dependencies is available only if all of them are.
/// </summary>
/// <param name="probes">Registered probes.</param>
/// <param name="logger">Logger.</param>
public sealed partial class NativeDependencyCapabilityContributor(
    IEnumerable<INativeDependencyProbe> probes,
    ILogger<NativeDependencyCapabilityContributor> logger) : ICapabilityContributor
{
    /// <summary>
    /// Gets the background probes started by the last <see cref="ContributeAsync"/> (MFC-1163): it completes when their
    /// flags are set. Already complete when no probe runs in the background.
    /// </summary>
    public Task BackgroundProbes { get; private set; } = Task.CompletedTask;

    /// <inheritdoc />
    /// <remarks>
    /// Returns once the foreground probes are done and their flags set. A capability that needs a background probe
    /// (<see cref="INativeDependencyProbe.RunsInBackground"/>) is set when <see cref="BackgroundProbes"/> completes.
    /// </remarks>
    public async Task ContributeAsync(ICapabilityService capabilities, CancellationToken cancellationToken)
    {
        var statuses = new Dictionary<INativeDependencyProbe, NativeDependencyStatus>();
        var background = probes.Where(probe => probe.RunsInBackground).ToList();
        foreach (var probe in probes.Where(probe => !probe.RunsInBackground))
        {
            statuses[probe] = await ProbeSafelyAsync(probe, cancellationToken);
        }

        var needsBackground = background.SelectMany(probe => probe.Capabilities).ToHashSet();
        Apply(capabilities, statuses, capability => !needsBackground.Contains(capability));
        if (background.Count == 0)
        {
            BackgroundProbes = Task.CompletedTask;
            return;
        }

        // Registered now, so they read "not checked yet" meanwhile: a capability without a flag counts as available.
        foreach (var capability in needsBackground)
        {
            capabilities.Get(capability);
        }

        BackgroundProbes = Task.Run(
            async () =>
            {
                try
                {
                    foreach (var probe in background)
                    {
                        statuses[probe] = await ProbeSafelyAsync(probe, cancellationToken);
                    }

                    Apply(capabilities, statuses, needsBackground.Contains);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    LogBackgroundFailed(ex);
                }
            },
            CancellationToken.None);
    }

    // A feature that needs several dependencies is available only if all of them are. The UI shows one reason; with
    // several missing dependencies it names the first, and the log lists them all.
    private void Apply(
        ICapabilityService capabilities,
        Dictionary<INativeDependencyProbe, NativeDependencyStatus> statuses,
        Func<CapabilityDefinition, bool> include)
    {
        var results = new Dictionary<CapabilityDefinition, List<NativeDependencyStatus>>();
        foreach (var probe in probes)
        {
            foreach (var capability in probe.Capabilities.Where(include))
            {
                if (!results.TryGetValue(capability, out var list))
                {
                    list = [];
                    results.Add(capability, list);
                }

                list.Add(statuses[probe]);
            }
        }

        foreach (var (capability, list) in results)
        {
            var problem = list.FirstOrDefault(status => !status.IsAvailable)?.Problem;
            if (problem is not null)
            {
                capabilities.SetUnavailable(capability, problem);
            }
            else
            {
                capabilities.SetAvailable(capability);
            }
        }
    }

    private async Task<NativeDependencyStatus> ProbeSafelyAsync(INativeDependencyProbe probe, CancellationToken cancellationToken)
    {
        NativeDependencyStatus status;
        try
        {
            status = await probe.ProbeAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogProbeFailed(ex, probe.DependencyName);
            return NativeDependencyStatus.Unavailable(CapabilityReasons.FailedToLoad(probe.DependencyName), detail: ex.Message);
        }

        if (!status.IsAvailable && status.Problem is null)
        {
            status = status with { Problem = CapabilityReasons.FailedToLoad(probe.DependencyName) };
        }

        if (status.IsAvailable)
        {
            LogAvailable(probe.DependencyName, status.Version, status.Location ?? "the default library path", status.Detail);
        }
        else
        {
            LogUnavailable(probe.DependencyName, status.Problem, status.Location, status.Detail);
        }

        return status;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Native dependency {Dependency}: available, version {Version}, at {Location}. {Detail}")]
    private partial void LogAvailable(string dependency, string? version, string location, string? detail);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Native dependency {Dependency}: unavailable, {Problem}, at {Location}. {Detail}")]
    private partial void LogUnavailable(string dependency, CapabilityReason? problem, string? location, string? detail);

    [LoggerMessage(Level = LogLevel.Error, Message = "Setting the flags of the background native dependency probes failed")]
    private partial void LogBackgroundFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Native dependency {Dependency}: the probe failed")]
    private partial void LogProbeFailed(Exception exception, string dependency);
}
