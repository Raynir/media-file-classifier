using System.Collections.Concurrent;

namespace MediaFileClassifier.Testing.Timing;

/// <summary>
/// Runs an async test body on one thread with a synchronization context, as the UI thread does in the app (MFC-1098).
/// Continuations after an <c>await</c> return to that thread one at a time, so view-model code that is only safe on the
/// UI thread (two fire-and-forget loads that both change one collection) can't interleave. Without it a headless test
/// resumes such code on thread-pool threads.
/// </summary>
public static class SingleThreadedContext
{
    /// <summary>
    /// Runs <paramref name="body"/> on a new thread whose synchronization context runs one piece of work at a time, and
    /// returns when the body has finished and every piece of work it posted has run.
    /// </summary>
    /// <param name="body">The test body.</param>
    /// <returns>A task that completes with the body, and faults with its exception.</returns>
    public static Task RunAsync(Func<Task> body)
    {
        ArgumentNullException.ThrowIfNull(body);

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var context = new QueueContext();
            SynchronizationContext.SetSynchronizationContext(context);
            Task task;
            try
            {
                task = body();
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
                return;
            }

            // Pump until the body is done, then drain what it left posted, e.g. a load still finishing.
            task.ContinueWith(_ => context.Complete(), TaskScheduler.Default);
            context.Pump();
            if (task.IsFaulted)
            {
                completion.SetException(task.Exception!.InnerExceptions);
            }
            else if (task.IsCanceled)
            {
                completion.SetCanceled();
            }
            else
            {
                completion.SetResult();
            }
        })
        {
            IsBackground = true,
            Name = nameof(SingleThreadedContext),
        };
        thread.Start();
        return completion.Task;
    }

    private sealed class QueueContext : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> queue = [];

        public override void Post(SendOrPostCallback d, object? state)
        {
            try
            {
                queue.Add((d, state));
            }
            catch (InvalidOperationException)
            {
                // Completed: work posted this late has nothing left to run for.
            }
        }

        public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException("Send isn't supported on the single-threaded test context.");

        public void Complete() => queue.CompleteAdding();

        public void Pump()
        {
            foreach (var (callback, state) in queue.GetConsumingEnumerable())
            {
                callback(state);
            }
        }
    }
}
