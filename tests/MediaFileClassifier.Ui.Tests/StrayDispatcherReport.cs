using System.Collections;
using System.Reflection;

namespace MediaFileClassifier.Ui.Tests;

/// <summary>
/// Names the work that took over the UI dispatcher when a test fails with Avalonia's wrong-thread error (MFC-1142,
/// MFC-1173). The headless session resets <c>Dispatcher.UIThread</c> before each test and builds the platform again;
/// a thread that posts to <c>Dispatcher.UIThread</c> in between (late work of an earlier test) makes a new dispatcher
/// that it owns, and the platform setup then throws. The work it posted is still queued on that dispatcher, so the
/// report lists the queued delegates and the owning thread: that is the test's culprit.
/// </summary>
internal static class StrayDispatcherReport
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    private const int MaxDepth = 64;

    /// <summary>
    /// Gets a value indicating whether <paramref name="exception"/> is Avalonia's wrong-thread error.
    /// </summary>
    /// <param name="exception">The test's exception.</param>
    /// <returns><c>true</c> for the wrong-thread error.</returns>
    public static bool IsWrongThread(Exception exception)
        => exception is InvalidOperationException
            && exception.Message.Contains("because a different thread owns it", StringComparison.Ordinal);

    /// <summary>
    /// Lists the delegates and threads reachable from <paramref name="dispatcher"/>, one per line.
    /// </summary>
    /// <param name="dispatcher">The dispatcher, or any object graph.</param>
    /// <returns>The lines; empty when nothing was found.</returns>
    public static IReadOnlyList<string> Describe(object? dispatcher)
    {
        var lines = new List<string>();
        try
        {
            Walk(dispatcher, 0, "dispatcher", lines, new HashSet<object>(ReferenceEqualityComparer.Instance));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The owning thread may still change the queue; keep what was found, and the test's own failure.
            lines.Add($"(the report stopped: {exception.GetType().Name}: {exception.Message})");
        }

        return lines;
    }

    private static void Walk(object? value, int depth, string path, List<string> lines, HashSet<object> seen)
    {
        if (value is null || depth > MaxDepth || value is string or MemberInfo || value.GetType().IsPrimitive || !seen.Add(value))
        {
            return;
        }

        switch (value)
        {
            case Delegate work:
                foreach (var one in work.GetInvocationList())
                {
                    lines.Add($"{path}: {one.Method.DeclaringType?.FullName}.{one.Method.Name} (target {one.Target?.GetType().FullName ?? "static"})");
                    AddOwners(one.Target, lines);
                }

                return;
            case Thread thread:
                lines.Add($"{path}: thread {thread.ManagedThreadId} '{thread.Name}' pool={thread.IsThreadPoolThread} alive={thread.IsAlive}");
                return;
            case Array items:
                var index = 0;
                foreach (var item in items)
                {
                    Walk(item, depth + 1, $"{path}[{index++}]", lines, seen);
                }

                return;
        }

        // Framework objects other than collections hold nothing of interest (locks, events, contexts).
        if (value.GetType().Namespace?.StartsWith("System", StringComparison.Ordinal) == true && value is not IEnumerable)
        {
            return;
        }

        for (var type = value.GetType(); type is not null && type != typeof(object); type = type.BaseType)
        {
            foreach (var field in type.GetFields(Fields))
            {
                if (!field.FieldType.IsValueType || field.FieldType.IsGenericType)
                {
                    Walk(field.GetValue(value), depth + 1, $"{path}.{Name(field)}", lines, seen);
                }
            }
        }
    }

    // An auto-property's field is <Name>k__BackingField.
    private static string Name(FieldInfo field)
        => field.Name.EndsWith(">k__BackingField", StringComparison.Ordinal) ? field.Name[1..field.Name.IndexOf('>', StringComparison.Ordinal)] : field.Name;

    // A lambda's target is a compiler closure: name the app objects it holds, which point to the test that made them.
    private static void AddOwners(object? target, List<string> lines)
    {
        if (target is null)
        {
            return;
        }

        foreach (var field in target.GetType().GetFields(Fields))
        {
            if (!field.FieldType.IsValueType && field.GetValue(target) is { } held
                && held.GetType().Namespace?.StartsWith("MediaFileClassifier", StringComparison.Ordinal) == true)
            {
                lines.Add($"    holds {field.Name}: {held.GetType().FullName}");
            }
        }
    }
}
