using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Desktop.Platform;

/// <summary>
/// The reason Windows shows on its shutdown screen for this app (<c>ShutdownBlockReasonCreate</c>). Refusing the closing
/// is what holds the shutdown; this only says why. The user can still choose to shut down anyway.
/// </summary>
/// <param name="logger">Logger.</param>
internal sealed partial class WindowsShutdownBlocker(ILogger<WindowsShutdownBlocker> logger) : IShutdownBlocker
{
    /// <inheritdoc />
    public IDisposable Block(nint window, string reason)
    {
        if (window != nint.Zero && !NativeMethods.ShutdownBlockReasonCreate(window, reason))
        {
            LogNotGiven();
        }

        return new Reason(window);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Windows didn't take the reason for holding its shutdown")]
    private partial void LogNotGiven();

    private sealed class Reason(nint handle) : IDisposable
    {
        public void Dispose()
        {
            if (handle != nint.Zero)
            {
                // It fails for a window that is gone already, which has no reason left anyway.
                _ = NativeMethods.ShutdownBlockReasonDestroy(handle);
            }
        }
    }
}
