using MediaFileClassifier.Infrastructure.Abstractions.Diagnostics;
using MediaFileClassifier.UseCases.Updates;

namespace MediaFileClassifier.Desktop.Updates;

/// <summary>
/// The last steps of a normal exit that concern the update (E19-S05-T02, D839, D851).
/// </summary>
internal static class UpdateExit
{
    /// <summary>
    /// Marks the run as ended cleanly, then hands a downloaded update to the installer. The order matters: the helper
    /// that applies the update restarts the app, and a restart that still found this run's marker would offer a crash
    /// report. Nothing of the app may run after it.
    /// </summary>
    /// <param name="marker">The run marker.</param>
    /// <param name="updates">The update service.</param>
    public static void CompleteCleanExit(IRunMarker marker, UpdateService updates)
    {
        ArgumentNullException.ThrowIfNull(marker);
        ArgumentNullException.ThrowIfNull(updates);

        marker.MarkCleanExit();
        updates.ApplyAfterExit();
    }
}
