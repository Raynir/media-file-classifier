using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MediaFileClassifier.Testing.Timing;

/// <summary>
/// Keeps the test process on the fast cores of a CPU that has fast and slow ones, so a performance bound measures the
/// code: Windows otherwise picks the core, and the same work takes about twice as long on a slow one (MFC-1237). It does
/// nothing without <see cref="TestPerformance.Enabled"/>, outside Windows, and on a CPU whose cores are all alike.
/// </summary>
public sealed class FastCores : IDisposable
{
    private const int LogicalProcessorOffset = 14;
    private const int EfficiencyClassOffset = 18;

    private readonly nint? before;

    private FastCores(nint? before) => this.before = before;

    /// <summary>
    /// Moves the process to the fast cores until the result is disposed.
    /// </summary>
    /// <returns>Puts the process back on all its cores when disposed.</returns>
    public static FastCores Use()
    {
        if (!TestPerformance.Enabled || !OperatingSystem.IsWindows())
        {
            return new FastCores(null);
        }

        using var process = Process.GetCurrentProcess();
        var before = process.ProcessorAffinity;
        var fast = before & FastMask();
        if (fast == 0 || fast == before)
        {
            return new FastCores(null);
        }

        process.ProcessorAffinity = fast;
        return new FastCores(before);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (before is { } affinity && OperatingSystem.IsWindows())
        {
            using var process = Process.GetCurrentProcess();
            process.ProcessorAffinity = affinity;
        }
    }

    // The logical processors of the highest efficiency class, which is the fastest; 0 if Windows doesn't tell.
    private static nint FastMask()
    {
        NativeMethods.GetSystemCpuSetInformation(null, 0, out var length, 0, 0);
        var buffer = new byte[length];
        if (length == 0 || !NativeMethods.GetSystemCpuSetInformation(buffer, length, out length, 0, 0))
        {
            return 0;
        }

        var highest = -1;
        nint mask = 0;
        for (var offset = 0; offset < length; offset += BitConverter.ToInt32(buffer, offset))
        {
            int efficiencyClass = buffer[offset + EfficiencyClassOffset];
            if (efficiencyClass > highest)
            {
                highest = efficiencyClass;
                mask = 0;
            }

            if (efficiencyClass == highest)
            {
                mask |= (nint)1 << buffer[offset + LogicalProcessorOffset];
            }
        }

        return mask;
    }

    private static class NativeMethods
    {
#pragma warning disable SYSLIB1054 // LibraryImport would need unsafe code in this project.
        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetSystemCpuSetInformation(byte[]? information, int bufferLength, out int returnedLength, nint process, int flags);
#pragma warning restore SYSLIB1054
    }
}
