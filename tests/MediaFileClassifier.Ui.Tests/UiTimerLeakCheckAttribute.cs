using System.Reflection;
using MediaFileClassifier.Ui.Tests;
using Xunit.v3;

[assembly: UiTimerLeakCheck]

namespace MediaFileClassifier.Ui.Tests;

/// <summary>
/// Fails a test that leaves a <see cref="UiTimer"/> running on the system clock (MFC-1176). Such a timer fires during
/// a later test, on a dispatcher that the headless session has reset in between, and its late work broke other tests
/// (MFC-1142). A test gives the code under test a <c>ManualClock</c>, or disposes what owns the timer.
/// </summary>
/// <remarks>
/// xunit runs <see cref="After"/> before it disposes the test class, and a class that keeps a <see cref="TestServices"/>
/// in a field disposes it there, which stops the timers of the container's view models. So while a container is
/// alive the check waits for its disposal (<see cref="TestServices.DisposeAsync"/> calls
/// <see cref="CheckAfterContainer"/>). The check stops the timers it reports, so the leak reaches no later test. It
/// stops nothing before a test: xunit builds the test class, and the container in it, before <see cref="Before"/>.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
internal sealed class UiTimerLeakCheckAttribute : BeforeAfterTestAttribute
{
    // The tests of this assembly run one at a time (TestApp), so plain fields hold the current test's state. Each live
    // container is kept with the test that built it: one that an earlier test never disposed (its class constructor
    // threw after building it) holds no later test's check back.
    private static readonly Dictionary<object, string?> LiveContainers = new(ReferenceEqualityComparer.Instance);
    private static bool checkPending;

    /// <inheritdoc />
    public override void Before(MethodInfo methodUnderTest, IXunitTest test) => checkPending = false;

    /// <inheritdoc />
    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        if (HasLiveContainer(test.UniqueID))
        {
            checkPending = true;
            return;
        }

        Check();
    }

    /// <summary>
    /// Counts a container that was built, for the current test.
    /// </summary>
    /// <param name="container">The container.</param>
    public static void ContainerBuilt(object container)
    {
        lock (LiveContainers)
        {
            LiveContainers[container] = TestContext.Current.Test?.UniqueID;
        }
    }

    /// <summary>
    /// Counts a container that was disposed, and runs the check that waited for the test's last one.
    /// </summary>
    /// <param name="container">The container.</param>
    /// <param name="check"><see langword="false"/> when disposing it failed: the test fails with that error instead.</param>
    public static void CheckAfterContainer(object container, bool check)
    {
        lock (LiveContainers)
        {
            LiveContainers.Remove(container);
        }

        if (!check || !checkPending || HasLiveContainer(TestContext.Current.Test?.UniqueID))
        {
            return;
        }

        checkPending = false;
        Check();
    }

    private static bool HasLiveContainer(string? test)
    {
        lock (LiveContainers)
        {
            return LiveContainers.ContainsValue(test);
        }
    }

    private static void Check()
    {
        var leaked = UiTimer.RunningOnSystemClock.ToArray();
        if (leaked.Length == 0)
        {
            return;
        }

        var lines = leaked.Select(timer => timer.Describe()).ToArray();
        foreach (var timer in leaked)
        {
            timer.Stop();
        }

        throw new InvalidOperationException(
            $"The test left {leaked.Length} UiTimer(s) running on the system clock (MFC-1176); give the code under test a ManualClock, or dispose what owns the timer:{Environment.NewLine}{string.Join(Environment.NewLine, lines)}");
    }
}
