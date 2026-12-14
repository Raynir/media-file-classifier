namespace MediaFileClassifier.Infrastructure.Abstractions.Diagnostics;

/// <summary>
/// Tells on the next start whether a run of the app ended without a clean exit (E19-S08, D851). A native crash, a
/// killed process or a power cut never reaches the managed exception handlers, so each run leaves a small marker file
/// when it starts and removes it when it exits cleanly; a marker left by a run that is no longer running is an unclean
/// exit. Each run has its own marker, so two app windows running side by side never see each other's.
/// </summary>
/// <remarks>
/// Every clean way out of the process must call <see cref="MarkCleanExit"/> first: the normal quit (the desktop entry
/// point does it), and the restart that applies an update (E19-S05), or every update would offer a crash report.
/// </remarks>
public interface IRunMarker
{
    /// <summary>
    /// Gets when this run started, as written in its marker; <see langword="null"/> until <see cref="Begin"/> ran.
    /// </summary>
    DateTimeOffset? StartedAt { get; }

    /// <summary>
    /// Gets the earlier runs that ended without a clean exit, newest last, as found by <see cref="Begin"/>.
    /// </summary>
    IReadOnlyList<UncleanExit> UncleanExits { get; }

    /// <summary>
    /// Writes this run's marker and looks for markers of runs that are no longer running. Call it once, first thing
    /// at startup. A marker that can't be written is logged by the caller's handling and never stops the app.
    /// </summary>
    /// <param name="version">The running app's version text, kept in the marker for the report.</param>
    void Begin(string version);

    /// <summary>
    /// Removes this run's marker, so the next start knows this run ended cleanly. Safe to call more than once and
    /// before <see cref="Begin"/>. Call it just before every clean exit, including the restart for an update.
    /// </summary>
    void MarkCleanExit();

    /// <summary>
    /// Removes the markers of <see cref="UncleanExits"/>, once they have been reported (or the user turned the report
    /// off), so each unclean exit is offered once. Markers of runs still running are never touched.
    /// </summary>
    void Acknowledge();
}

/// <summary>
/// A run of the app that ended without a clean exit.
/// </summary>
/// <param name="StartedAt">When the run started.</param>
/// <param name="Version">The version that ran, e.g. <c>1.6.0 (a1b2c3d)</c>.</param>
public sealed record UncleanExit(DateTimeOffset StartedAt, string Version);
