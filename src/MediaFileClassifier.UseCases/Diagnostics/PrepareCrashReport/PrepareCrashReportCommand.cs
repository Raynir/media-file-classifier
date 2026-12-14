using MediatR;

namespace MediaFileClassifier.UseCases.Diagnostics.PrepareCrashReport;

/// <summary>
/// Run once at startup, after the last library opened (E19-S08-T01, D851, D852, D855): deletes saved reports older
/// than 30 days, and if the last run didn't close properly and the user wants the offer, builds and saves the crash
/// report of the newest such run. The unclean-exit markers are cleared either way, so each event is offered once.
/// </summary>
/// <param name="Text">The localized lines of the report.</param>
public sealed record PrepareCrashReportCommand(DiagnosticsReportText Text) : IRequest<CrashReport?>;
