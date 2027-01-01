using System.ComponentModel;
using System.Diagnostics;
using MediaFileClassifier.Desktop.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Updates;

namespace MediaFileClassifier.Desktop.Updates;

/// <summary>
/// Finds other processes of the same program file. Velopack's <c>Update.exe</c> ends every process that runs from the
/// install folder, so the path is what counts: it also finds copies with another data folder, copies that are still
/// starting, and older versions, which <see cref="RunningCopies"/> can't.
/// </summary>
/// <param name="processId">The process whose other copies are looked for: this one, or another one in tests.</param>
internal sealed class WindowsRunningAppCopies(int processId) : IRunningAppCopies
{
    /// <summary>
    /// Initializes a new instance of the <see cref="WindowsRunningAppCopies"/> class for this process.
    /// </summary>
    public WindowsRunningAppCopies()
        : this(Environment.ProcessId)
    {
    }

    /// <inheritdoc />
    public bool IsAnotherRunning()
    {
        // Asked of Windows for this process too, so that both paths are written the same way.
        if (NativeMethods.ProcessImagePath(processId) is not { } own)
        {
            return false;
        }

        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(own));
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            return false;
        }

        try
        {
            return processes.Any(process => process.Id != processId
                && string.Equals(NativeMethods.ProcessImagePath(process.Id), own, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }
}
