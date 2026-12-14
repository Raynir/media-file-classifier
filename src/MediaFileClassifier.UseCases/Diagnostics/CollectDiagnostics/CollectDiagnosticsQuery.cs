using MediatR;

namespace MediaFileClassifier.UseCases.Diagnostics.CollectDiagnostics;

/// <summary>
/// Collects the diagnostics for Help › Copy diagnostics (E19-S08-T03, D854): the same redacted report as a crash
/// report, with the collection time in place of the last run and the last lines of the current log.
/// </summary>
/// <param name="Version">The running app's version text, e.g. <c>1.6.0 (a1b2c3d)</c>.</param>
/// <param name="Text">The localized lines of the report.</param>
public sealed record CollectDiagnosticsQuery(string Version, DiagnosticsReportText Text) : IRequest<DiagnosticsReport>;

/// <summary>
/// Handles <see cref="CollectDiagnosticsQuery"/>.
/// </summary>
/// <param name="builder">Builds the report.</param>
/// <param name="clock">The clock.</param>
public sealed class CollectDiagnosticsQueryHandler(DiagnosticsReportBuilder builder, TimeProvider clock)
    : IRequestHandler<CollectDiagnosticsQuery, DiagnosticsReport>
{
    /// <inheritdoc />
    public Task<DiagnosticsReport> Handle(CollectDiagnosticsQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return builder.BuildAsync(request.Version, request.Text, lastRunStartedAt: null, before: null, clock.GetUtcNow(), cancellationToken);
    }
}
