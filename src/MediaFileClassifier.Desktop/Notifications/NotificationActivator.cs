using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using MediaFileClassifier.Desktop.Platform;

namespace MediaFileClassifier.Desktop.Notifications;

/// <summary>
/// Receives the click that Windows started this process for (D1351): Windows calls a COM class with the clicked text.
/// </summary>
internal static partial class NotificationActivator
{
    private const uint ClsctxLocalServer = 4;

    // One click for each process: the next one starts another, which finds this copy running.
    private const uint RegclsSingleUse = 0;

    /// <summary>
    /// Waits for the click.
    /// </summary>
    /// <param name="classId">The COM class of the app's identity.</param>
    /// <param name="timeout">How long to wait.</param>
    /// <returns>The clicked text, or <see langword="null"/> when no click came. Empty when Windows can't pass it on, so that the app opens anyway.</returns>
    public static string? WaitForClick(Guid classId, TimeSpan timeout)
    {
        // Not on the main thread: that one belongs to the UI and would have to pump messages for the call to arrive.
        string? clicked = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                clicked = Listen(classId, timeout);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        })
        {
            IsBackground = true,
            Name = "Notification click",
        };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        thread.Join();
        return failure switch
        {
            null => clicked,
            _ when NotificationRegistration.IsExpected(failure) => string.Empty,
            _ => throw failure,
        };
    }

    private static string? Listen(Guid classId, TimeSpan timeout)
    {
        // Not disposed: a click that comes too late still sets it.
        var received = new ManualResetEventSlim();
        string? clicked = null;
        var factory = new Factory(text =>
        {
            clicked = text;
            received.Set();
        });
        var wrappers = new StrategyBasedComWrappers();
        var unknown = wrappers.GetOrCreateComInterfaceForObject(factory, CreateComInterfaceFlags.None);
        try
        {
            Marshal.ThrowExceptionForHR(NativeMethods.CoRegisterClassObject(classId, unknown, ClsctxLocalServer, RegclsSingleUse, out var cookie));
            try
            {
                return received.Wait(timeout) ? clicked : null;
            }
            finally
            {
                _ = NativeMethods.CoRevokeClassObject(cookie);
            }
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }

    [GeneratedComClass]
    internal sealed partial class Factory(Action<string> clicked) : IClassFactory
    {
        private const int NoAggregation = unchecked((int)0x80040110);

        public int CreateInstance(nint outer, in Guid interfaceId, out nint instance)
        {
            instance = 0;
            if (outer != 0)
            {
                return NoAggregation;
            }

            var unknown = new StrategyBasedComWrappers().GetOrCreateComInterfaceForObject(new Callback(clicked), CreateComInterfaceFlags.None);
            try
            {
                return Marshal.QueryInterface(unknown, interfaceId, out instance);
            }
            finally
            {
                Marshal.Release(unknown);
            }
        }

        public int LockServer(int locked) => 0;
    }

    [GeneratedComClass]
    internal sealed partial class Callback(Action<string> clicked) : INotificationActivationCallback
    {
        public int Activate(string appId, string? arguments, nint data, uint count)
        {
            clicked(arguments ?? string.Empty);
            return 0;
        }
    }
}

/// <summary><c>IClassFactory</c>.</summary>
[GeneratedComInterface]
[Guid("00000001-0000-0000-c000-000000000046")]
internal partial interface IClassFactory
{
    [PreserveSig]
    int CreateInstance(nint outer, in Guid interfaceId, out nint instance);

    [PreserveSig]
    int LockServer(int locked);
}

/// <summary><c>INotificationActivationCallback</c>: Windows calls it for a clicked notification.</summary>
[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("53e31837-6600-4a81-9395-75cffe746f94")]
internal partial interface INotificationActivationCallback
{
    [PreserveSig]
    int Activate(string appId, string? arguments, nint data, uint count);
}
