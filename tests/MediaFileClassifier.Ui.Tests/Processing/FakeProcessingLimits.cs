using MediaFileClassifier.Infrastructure.Abstractions.Jobs;

namespace MediaFileClassifier.Ui.Tests.Processing;

/// <summary>
/// A processing level the test sets.
/// </summary>
internal sealed class FakeProcessingLimits : IProcessingLimits
{
    public event EventHandler? Changed;

    public ProcessingLimitState Current { get; private set; } = ProcessingLimitState.FullSpeed;

    public void Set(ProcessingLevel level, ProcessingLimitReason reason = ProcessingLimitReason.None, DateTimeOffset? until = null, bool? filesAtFullSpeed = null)
    {
        // As the limiter does: the schedule alone leaves the files at full speed.
        Current = new ProcessingLimitState(level, reason, false, until, filesAtFullSpeed ?? reason == ProcessingLimitReason.Schedule);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void IgnoreLimits()
    {
        Current = Current with { IsIgnored = true };
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void UseLimitsAgain()
    {
        Current = Current with { IsIgnored = false };
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
