using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using Xunit.Sdk;
using Xunit.v3;

// Avalonia keeps the UI dispatcher and the locator in statics. For every test, the headless session resets
// Dispatcher.UIThread and builds the platform again on its own thread. A test that touches Avalonia on an xUnit
// worker thread at the same time recreates the dispatcher bound to that thread, and the platform setup then throws
// "a different thread owns it" (MFC-984). So the tests in this assembly run one at a time.
[assembly: Parallelization(Mode = ParallelMode.None)]

namespace MediaFileClassifier.Ui.Tests;

/// <summary>
/// Runs UI tests on a headless Avalonia platform, with the app's own theme and resources.
/// Avalonia.Headless.XUnit doesn't support xunit.v3 4.x yet, so tests dispatch through the session directly.
/// Tests in this assembly don't run in parallel; see the assembly attribute above.
/// </summary>
public static class TestApp
{
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(TestApp));

    /// <summary>
    /// Builds the headless app. Called by the session.
    /// </summary>
    /// <returns>The app builder.</returns>
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());

    /// <summary>
    /// Runs a test body on the UI thread.
    /// </summary>
    /// <param name="action">Test body.</param>
    /// <returns>A task that completes when the body has run.</returns>
    public static Task RunAsync(Action action) => ReportStrayDispatcher(Session.Dispatch(action, TestContext.Current.CancellationToken));

    /// <summary>
    /// Runs an async test body on the headless UI thread, for code that decodes bitmaps or touches controls between awaits.
    /// </summary>
    /// <param name="action">The body.</param>
    /// <returns>A task that completes when the whole body has run, and fails if the body fails.</returns>
    /// <remarks>
    /// The body goes through the session's <c>Func&lt;Task&lt;TResult&gt;&gt;</c> overload, which keeps the headless
    /// dispatcher running until the body's task ends. Passing the body as a plain <c>Func&lt;Task&gt;</c> would bind to
    /// <c>Func&lt;TResult&gt;</c>: the returned task would end at the body's first await and hide later failures (MFC-1141).
    /// </remarks>
    public static Task RunAsync(Func<Task> action)
        => ReportStrayDispatcher(Session.Dispatch(
            async () =>
            {
                await action();
                return true;
            },
            TestContext.Current.CancellationToken));

    // On Avalonia's wrong-thread error, adds the work queued on the UI dispatcher to the failure: it names the late
    // work of an earlier test that took the dispatcher over during this test's setup (MFC-1142, MFC-1173).
    private static async Task ReportStrayDispatcher(Task test)
    {
        try
        {
            await test;
        }
        catch (Exception exception) when (StrayDispatcherReport.IsWrongThread(exception))
        {
            var lines = StrayDispatcherReport.Describe(Dispatcher.UIThread);
            throw new InvalidOperationException(
                $"{exception.Message} Work queued on the UI dispatcher (MFC-1142):{Environment.NewLine}{string.Join(Environment.NewLine, lines)}",
                exception);
        }
    }
}
