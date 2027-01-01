# Background processing

The job system (E05-S01) runs every long operation: import stages, AI analysis, full hashing and maintenance. The API is in `Infrastructure.Abstractions/Jobs`, the implementation in `Infrastructure.Jobs`, and the tables in `Infrastructure.DataAccess`.

## Model

- **Job** (`ProcessingJob`): a type, a description, a target (library, folder or item set), a priority and a state. States follow `ProcessingJobStateTransitions`: `Queued → Running → Completed`, or `Failed`, `Cancelled`, and `WaitingForModel` (E06-S12). `Paused` is reserved for E05-S05.
- **Work item** (`WorkItem`): one stage for one media item, or for the job's whole target, e.g. `thumbnail` for one item. It has a resource pool, the job's priority, a state (`WorkItemStateTransitions`), an attempt count, the last error and an optional JSON payload.
- **Storage:** both are rows in the library database (`processing_job`, `work_item`, schema version 4), written through the serialized writer (D072). So unfinished work survives a crash or a restart.
- **Job outcome:** when a job's last work item finishes, the job is `Completed` if any item completed, even when others failed (they keep their error for a retry, E05-S04), and `Failed` only if they all failed.

## Using it from another Epic

1. **Write a stage handler** for each stage, and register it in your module:

   ```csharp
   internal sealed class ThumbnailStage(IThumbnailRenderer renderer) : IStageHandler
   {
       public string Stage => "thumbnail";

       public ResourcePool Pool => ResourcePool.Cpu;

       public async Task HandleAsync(WorkItemContext context, CancellationToken cancellationToken)
       {
           var item = await context.Library.Items.GetAsync(context.WorkItem.ItemId!.Value, cancellationToken);
           await renderer.RenderAsync(item!, context.Library.Layout, cancellationToken);
           await context.Scheduler.EnqueueWorkAsync(context.WorkItem.JobId, [new WorkItemRequest("register", item!.Id)], cancellationToken);
       }
   }

   services.TryAddEnumerable(ServiceDescriptor.Singleton<IStageHandler, ThumbnailStage>());
   ```

   - **Stage keys** are stored with each work item, so keep them stable.
   - **Commit once, at the end.** A cancelled or failed work item must leave no partial result.
   - **Pass the cancellation token** to everything slow: file reads, ONNX, HTTP, FFmpeg. It's cancelled when the job is cancelled, and 2 seconds after the library starts closing.
   - **Throwing** fails the work item with the exception's message. Other work items carry on.
   - **Next stages** are enqueued with `EnqueueWorkAsync` on the same job, so they share its priority, progress and cancellation.

2. **Enqueue a job** through the open library's scheduler:

   ```csharp
   var scheduler = jobSystem.Current ?? throw new InvalidOperationException("No library is open.");
   var jobId = await scheduler.EnqueueJobAsync(
       new JobRequest("import", "Import 2024 photos", JobPriority.Import, [.. files.Select(file => new WorkItemRequest("fingerprint", file.Id))])
       {
           FolderId = folder.Id,
       },
       cancellationToken);
   ```

3. **Cancel** with `CancelJobAsync(jobId)`: queued work items are cancelled, running ones get their token cancelled, and finished ones keep their results.

   **Stop order.** `CancelJobAsync` and `PauseJobAsync` stop the running work first (a pause starts its 2 s grace first) and then store the job's state. While that write waits (`BeginStop`/`EndStop`), none of the job's work starts, and stopped work isn't recorded before the outcome is known (`SettleStoppedAsync`); if the write fails, or its caller gives up, the stopped work is queued and runs again. A job that has passed its point of no return can't be cancelled: the handler calls `WorkItemContext.BeginFinalStep(token)` right before it commits something that can't be rolled back, and from then on `CancelJobAsync` returns false and the job ends Completed (the metadata import does this right before its merge commits, see `docs/library-package-format.md`). A pause that late is stored and the job still ends Completed. Work that completes in the moment before a cancel is stored ends the job as Completed, not Cancelled.

4. **Boost** what's on screen with `Boost(itemIds)`. The media browser (E14) calls it with the visible items whenever the view scrolls; each call replaces the previous set.

## Scheduling

- **Pools:** I/O, CPU and AI, each with its own concurrency limit. The defaults are 4 for I/O, `IHardwareInfo.DefaultParallelism` for the CPU, and 1 for AI. `AppSettings.Processing` overrides them, and `SetPoolLimit` changes them at runtime (E17).
- **Processing levels (E05-S06, D1021 to D1028):** `ProcessingLimiter` picks a level from the settings (`ThrottlingSettings`), the power source and whether the computer is in use. `JobSystem` hands it to the scheduler, which changes without restarting jobs.
  - **Slow down:** a quarter of the file and thumbnail jobs (at least 1), and one AI item at a time. The AI pool rests after each item for as long as it took. A rest ends at once at full speed, when its job is cancelled, or when the library closes. Time the computer sleeps isn't work: waking ends a rest and starts the running item's time again.
  - **Pause AI analysis:** the AI pool is held, and its running item gets the usual 2 seconds and goes back to the queue. The other pools run as in Slow down. It's neither the user's pause nor `HoldPool`, so `IsPoolPaused` and `IsPoolHeld` stay false.
  - On battery the default is Slow down, and while the computer is in use Full speed. The strictest wins. The reason shown for equal ones follows the order of `ProcessingLimitReason`.
  - In use means input, a full-screen app, or both. Slowing down is immediate. Speeding up needs 30 seconds of steady mains power, or the chosen time (1, 5, 10 or 30 minutes) without either. A locked session is idle at once.
  - `IProcessingLimits` has the state for the UI (level, reason, ignored, until when) and `IgnoreLimits()`, which lasts until nothing is left that can run, the library closes or the app quits. Work that's paused, or waits for a model, a folder or a provider, doesn't count.
  - `IJobScheduler.RunNowAsync` runs one job at full speed until it ends or the library closes. Stages that are never limited, such as the metadata export and import, implement `ILimitExemptStage`.
  - `IPowerStatus`, `IUserActivityMonitor` and `IFullScreenMonitor` come from the platform head. Without them the capabilities `platform.power-status`, `platform.user-activity` and `platform.full-screen` are off, and they don't slow anything down.
  - **Schedule (MFC-618):** off by default. When on, the AI pool is held outside its hours (22:00 to 07:00 unless changed), with `Until` set to the next start. A running AI item gets the usual 2 seconds. File and thumbnail jobs stay at full speed (`FilesAtFullSpeed`) unless the battery or in-use limit applies too.
    - `DailyHours` follows the local clock: hours may cross midnight, a repeated hour counts twice, a skipped one doesn't count, and equal times limit nothing.
    - A timer is set for the next start or end. The local time and zone are read again at least every minute, and on waking, so a changed clock or time zone is noticed within a minute.
  - `IPowerStatus.HasBattery` tells whether there's a battery, for the settings page. Unknown counts as none.
- **Order:** user-initiated actions first, then boosted items, then by `JobPriority` (import, AI analysis, full hashing, maintenance), then oldest first.
- **Dispatcher:** one loop per open library, on the thread pool, never on the UI thread. It reads ahead up to 64 queued work items per pool from the database, in run order, and reads again when new work arrives. Handlers run on thread-pool threads.

## Library lifetime

Whoever opens and closes libraries (E02) calls the `IJobSystem`:

- **After opening:** `StartAsync(library)`. Work items left `Running` by a crash or by quitting go back to `Queued`, and their jobs too. Processing then resumes at once, or waits for `Resume()` when `AppSettings.Processing.ResumeOnOpen` is `Ask`.
- **Before closing:** `StopAsync()`. No new work starts, running work gets 2 seconds to finish, and the rest is cancelled and put back in the queue. Nothing is written to the library after it returns.
- **Closing (D1339, D1340, D1342):** `QuitGuard` handles the main window's closing, and `CloseDecision` says what it does from the reason, the setting "When I close the window" and the running work: quit, ask, or hide to the system tray (`WindowTray`). Only the window's own closing hides by itself. Before it quits, it stops the jobs. **Library › Exit** closes the window the same way.
- **When the work is done while hidden (MFC-612):** `HiddenWork` looks once a second, and every 5 seconds while work is left. `RemainingWork` counts more than closing does: also downloads, maintenance, bulk actions, duplicate resolution, sidecar writing and an update restart that waits for the work. After 30 seconds without work, and not while everything is paused, Windows says "All work is done" (only for the work that remained when the window was hidden, then for new results), and with `general.quitWhenDone` the app quits as from the icon's menu. Work that can't be counted, such as after a lost drive, keeps the app running.

## Progress (E05-S02)

Producers report nothing: `IJobProgress` derives each job's progress from its work items. `JobProgressTracker` (in `Infrastructure.Jobs`) is seeded from the library when it opens and kept up to date by the scheduler, so reading it never touches the database.

- **Counters** are per job and stage, in work items: total, done and failed. Cancelled work items leave the total.
- **Current stage:** the per-item stage with the most pending work, i.e. the one furthest behind. A whole-target stage (no `ItemId`) is shown only when nothing else is pending.
- **Growing totals:** while a job has a whole-target work item queued or running (e.g. `import.discover`), its total is shown as "so far", and it gets no estimate.
- **Estimate:** pending work items divided by the throughput of the last 30 seconds (shorter right after the start), once 10 work items finished and 5 seconds passed. The summary uses all jobs' throughput together.
- **To the UI:** `ProgressFeed` (Ui) samples a fresh snapshot on the UI thread at most every 500 ms, coalescing everything in between, and every 500 ms while jobs are active. `ProcessingStatusSegment` shows it in the status bar; name a stage with a `Stage_<key>` string in `Strings.resx`, otherwise the job's description is used.

## Not here yet

- The processing panel, retries and pausing are E05-S03 to S05.
- The import pipeline (E03-S07, `docs/import-pipeline.md`) is the first user of this API; the maintenance commands (E02) come next.
