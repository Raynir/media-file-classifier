# Testing

How tests are written, shared and run. xunit v3 on Microsoft.Testing.Platform (MTP, `global.json`).

## Projects

| Project | Tests |
|---|---|
| `Domain.Tests` | Domain types. No I/O. |
| `UseCases.Tests` | MediatR handlers, against fakes. |
| `Infrastructure.Tests` | The `Infrastructure.*` implementations, against real SQLite and temp folders. |
| `Ui.Tests` | View models and views (Avalonia headless), including the full-DI composition tests. |
| `Desktop.Tests` | The Windows-only services of the Desktop head, against the real OS and temp folders, e.g. the Recycle Bin (`WindowsFileTrash`); a test that trashes a file leaves its few bytes in that machine's Recycle Bin. |
| `Evaluation.Tests` | The evaluation runner and corpus. |
| `Testing` | Not a test project: the shared fakes and helpers below. |

## Shared fakes and helpers

- **A fake or helper that two test files need goes in `tests/MediaFileClassifier.Testing`**, in a folder by what it fakes (`AI`, `Libraries`, `Settings`, …). Don't copy it into the second file.
- A fake **may stay local to one file** when it is specific to that test's scenario (it scripts one sequence of calls, or records for one assertion). Move it the day a second file needs it.
- Prefer a simple working fake (in-memory store, fixed value) over one whose members throw `NotSupportedException`. A fake that throws makes the next test's author write another fake.
- `Testing` references only `Infrastructure.Abstractions` (D062), so a helper that needs more (the `Ui` project, the `Infrastructure.*` implementations) lives in the test project that has the references. That is why `TestServices` and `TestLocalizer` are in `Ui.Tests`.
- What exists today:

| Helper | Project | Use |
|---|---|---|
| `FakeSender` | `Testing` | MediatR `ISender` base: override `Handle` to switch on the request |
| `ForwardingSender` | `Testing` | An `ISender` that passes everything to an inner (real) sender; override `Send` to answer some requests |
| `FakeHardwareInfo` | `Testing` | `IHardwareInfo` with a preferred provider, optional GPU, cores, memory and parallelism |
| `InMemoryModelStore`, `SingleEntryModelCatalog` | `Testing` | `IModelStore` and `IModelCatalog` without files |
| `InMemorySettingsStore`, the fake AI providers, `SampleMedia` | `Testing` | Settings, AI providers and the sample media |
| `InMemoryNotificationHistoryStore` | `Testing` | `INotificationHistoryStore` without files, for a container that calls `AddUi` without `AddInfrastructure` |
| `FakeFileTrash` | `Testing` | `IFileTrash` that touches no file: reports every path as moved unless a result is set for it, and records the calls |
| `TemporaryFolder`, `TemporaryLibrary` | `Testing` | Disposable temp folder, and a library in one |
| `TestPerformance` | `Testing` | Whether performance bounds are asserted (`MFC_PERF_TESTS=1`), see [Timing tests](#timing-tests-and-parallelism) |
| `FastCores` | `Testing` | Keeps a speed test on the CPU's fast cores with `MFC_PERF_TESTS=1`; the same work takes about twice as long on a slow core (MFC-1237) |
| `TestWait`, `ManualClock` | `Testing` | Waiting for a condition, and the one fake `TimeProvider`; see [Waiting in tests](#waiting-in-tests) |
| `UnloggedWriteExtensions` | `Testing` | The metadata writes without a `MetadataOperation`, for tests that only set values up. They are logged as edits; production code has to say what it does |
| `HistoryCheck` | `Infrastructure.Tests` | Finds values that differ from what the edit history says. `LibraryTestBed` runs it on dispose; set `ChecksHistory = false` when a test writes rows straight into the tables |
| `TestLocalizer.EnUs()`, `FakeModelDialogs`, `TestServices`, `NoThumbnails` | `Ui.Tests` | Need the `Ui` project, so they can't live in `Testing` |

### Naming shared helpers

One public type per file, the file named after the type, in a folder by area (`AI`, `Libraries`, `Media`, `Models`, `Settings`, …) and namespace `MediaFileClassifier.Testing.<Folder>`.

| Prefix / shape | Use for | Example |
|---|---|---|
| `Fake<Interface>` | A stand-in with settable results and recorded calls | `FakeAiProvider`, `FakeHardwareInfo` |
| `InMemory<Interface>` | A working implementation that keeps its state in memory | `InMemorySettingsStore`, `InMemoryModelStore` |
| `Temporary<Thing>` | A disposable resource on disk that cleans up | `TemporaryFolder`, `TemporaryLibrary` |
| `Test<Thing>` (static) | A factory or builder, not an implementation | `TestLocalizer`, `TestServices` |

A scenario-specific fake kept local to one file is a private nested class named for the scenario (`FailingImportStore`), not `Fake…`.

## The rules in short

What a test here must and must not do (decisions D738–D764 of MFC-1122). Each line links to the section with the details.

- **Targets (D738):** the full local `dotnet test` takes at most 4 minutes and the CI Windows job at most 8. No known-flaky test stays open: a red develop run caused by a flaky test gets a `flaky-test` bug the same day. A test that fails only in the full run is a bug in the test.
- **Size (D739, D744):** a test takes at most 5 s in the default run on CI; a slower one is made faster or marked `[Large]` ([Large tests](#large-tests), [Duration checks](#duration-checks-nightly-run-and-stress-script)).
- **No sleeping (D740):** wait with `TestWait.UntilAsync`, hold work on a gate, or move a `ManualClock`. Time-based product code takes a `TimeProvider` (D741, D758–D760), and Ui view models use `UiTimer` (D763) ([Waiting in tests](#waiting-in-tests)).
- **Banned APIs (D746):** `Thread.Sleep`, `Task.Delay` without a `TimeProvider`, `DateTime`/`DateTimeOffset` `Now`/`UtcNow`, `TimeProvider.System`, `SqliteConnection.ClearAllPools` and `Directory.Delete` fail the build; see [Banned APIs](#banned-apis).
- **Libraries and files (D742, D743, D751):** create libraries from the template (`LibraryTestBed`), touch no process-wide state, and clean up only through `TemporaryFolder` / `TemporaryLibrary` ([Temp folders](#temp-folders), [Test libraries](#test-libraries-template-copy-and-sqlite-pools)).
- **Parallelism (D743):** xunit's defaults stay; only a test whose budget is the point goes in the non-parallel timing collection ([Timing tests and parallelism](#timing-tests-and-parallelism)).
- **No retries (D745):** no run, local or CI, retries a failed test (no `--retry-failed-tests`). A flaky failure is fixed, not re-run until green. Prove a fix with `tools/Test-Stress.ps1` (D749).
- **No ID order (D750):** IDs are UUIDv7, so IDs made in the same millisecond sort randomly. Compare unordered results as sets, or order by a property the test set; pick items by property, never "the first N by ID".
- **Ui tests (D761, D762):** a test whose view model posts to `Dispatcher.UIThread` runs its body in `TestApp.RunAsync`; synchronous bodies keep `Pump.Until`, async bodies use `TestWait.UntilAsync` ([Waiting in tests](#waiting-in-tests), [View models that post to the UI thread](#view-models-that-post-to-the-ui-thread)).
- **Full runs on this machine:** one full suite at a time (the coordinator's `full-run.lock`, which `tools/Test-Stress.ps1` honours too); plain `dotnet test`, never `--hangdump` ([Running and filtering](#running-and-filtering)).

## Naming and structure

- One test class per class under test, named `<ClassUnderTest>Tests`, in a folder that mirrors the source folder. Flow tests that cross layers are `<Flow>FlowTests`.
- Test methods are `Subject_Condition_Expectation`, e.g. `Boost_RunsWorkForOnScreenItemsFirst_AsTheViewScrolls`.
- Arrange, act, assert, with no logic in the test. Use `[Theory]` for the same check over several inputs.
- Pass `TestContext.Current.CancellationToken` to every async call that takes a token (xunit1051). Keep it in one `Token` property per class.
- Never delete or weaken an assertion to make a refactor fit.

## Running and filtering

Build output keeps only the win-x64 natives and no native `.pdb` files (`tools/PruneNativeRuntimes.targets`, imported by Desktop and `tests/Directory.Build.targets`), so a full build leaves about 0.6 GB of `bin` per worktree. Output paths are unchanged (`bin/Debug/<tfm>/`). A new Windows head or test project outside `tests/` imports the same file.

Run from the repository root. Several `--filter-class` and `--filter-method` flags combine in one run:

```powershell
dotnet test                                                              # everything, 7-10 minutes (Infrastructure.Tests alone about 6.5)
dotnet test --project tests/MediaFileClassifier.Ui.Tests -- --filter-class "*CreateLibraryFlowTests"
dotnet test --project tests/MediaFileClassifier.Ui.Tests --no-build -- --filter-method "*.MethodName"
```

- **Don't build while a test run holds the DLLs.** The test host locks them, and the build fails with MSB3021/MSB3027. Wait for the run to end, or stop it.
- **Full runs end by themselves.** Every test project runs with the hang dump on (`tests/Directory.Build.targets`, MFC-1083): a test host that shows no test activity for 10 minutes (no test starting or ending; the timer restarts with every test, so a long run is fine) gets its stacks dumped to `TestResults/*_hang.dmp` (under the folder you ran `dotnet test` from) and is stopped. On CI (`CI=true`) the timeout is 3 minutes, and xunit waits 300 s instead of 10 s for a host that is still alive after its tests (`tests/ci.xunit.runner.json`), so such a host is dumped too instead of being forced out with exit code 7 and "Foreground threads were left running" (MFC-1168). The dumps are in the `test-results` artifact. Change the timeout with `-p:MfcHangDumpTimeout=30m` (a project that really needs longer), or switch it off with `-p:TestingPlatformCommandLineArguments=`. The summary prints only at the end, so a run is silent while it works; expect about 4 minutes for everything (`Infrastructure.Tests` alone 4 minutes, Large tests left out) and about 20 seconds for `Ui.Tests`; with `MFC_LARGE_TESTS=1` `Infrastructure.Tests` takes 7 minutes.
- **Reading a hang:** if the summary shows 0 failed tests but a project "failed" with exit code -1 (or a hang dump exists), a test host did not exit after its tests (it sits at 0 CPU), and it is not a test failure. Re-run that project alone (`dotnet test --project tests/<Project>`) to confirm that its tests pass, and say so in the PR. Timeouts and failures under load while another worker runs a full suite are a different matter: see "Timing tests and parallelism".
- **Diagnosing a hang:** a test process with constant CPU and no summary is deadlocked. Run with `--no-build`, filter by class and then by method. A shorter timeout for one run goes right after `dotnet test`:

  ```powershell
  dotnet test --project tests/MediaFileClassifier.Ui.Tests -p:MfcHangDumpTimeout=3m
  ```
- **Options work with or without `--`** (`dotnet test --project X --filter-class "*Foo"` and `dotnet test --project X -- --filter-class "*Foo"` are the same), but never put a path-valued option such as `--results-directory <path>` after the `--`: `dotnet test` then reads the path as a project directory and fails at once. Put it before the `--`, or leave it out.
- Slow or network tests are opt-in by environment variable; see [Opt-in tests](development-workflow.md#opt-in-tests). Tests that need a big fixture are `[Large]`, see [Large tests](#large-tests).

## Large tests

A test that needs a big fixture takes tens of seconds even alone, and it is the critical path of the whole run: one 100k-item test kept `Infrastructure.Tests` at 10 minutes while the rest took 4.5 (MFC-1122). Such a test is marked **Large** (D739, MFC-1123), and a plain `dotnet test` (and the pull-request CI) leaves it out.

- **What counts as Large:** a test that needs thousands of items or more (about 1000 and up with real writes), one library per schema version, a VACUUM or backup of a large database, an import or scan of a real corpus, or a benchmark, and that takes more than 30 s on this machine. A test that is only slow because of a fixed delay is not Large: make it faster (D745, 5 s per default-run test).
- **How to mark it:** put `[Large]` (`MediaFileClassifier.Testing.Sizing`) on the test method or class. It adds the xunit trait `Size=Large`; that trait is the only name filters and workflows use.
- **How the default run leaves them out:** `tests/Directory.Build.targets` adds `--filter-not-trait "Size=Large"` to every test project unless `MFC_LARGE_TESTS=1` is set. If you override `-p:TestingPlatformCommandLineArguments=` yourself, add the filter to it.
- **Running them:**

  ```powershell
  $env:MFC_LARGE_TESTS = "1"; dotnet test                                        # everything, Large included
  $env:MFC_LARGE_TESTS = "1"; dotnet test --project tests/MediaFileClassifier.Infrastructure.Tests --filter-trait "Size=Large"   # only the Large tests
  ```

  `--filter-method`, `--filter-class` and `--filter-trait` combine with the default exclusion by AND, so running one Large test by name without `MFC_LARGE_TESTS=1` finds nothing (exit code 8 or "Zero tests ran").
- **Cost (2026-12-09, `Infrastructure.Tests` alone):** 2540 default tests in 3 min 59 s; all 2559 with `MFC_LARGE_TESTS=1` in 7 min 05 s. The 19 Large tests are 0.7 % of the tests and 44 % of the time.
- **Large tests must pass.** They run nightly in CI (MFC-1125), and run them yourself with `MFC_LARGE_TESTS=1` when you change the code they cover (libraries and schema, maintenance, duplicate detection, statistics, review queue, import, monitoring). Run them on their own, not next to timing tests.
- A speed bound in a Large test stays behind `TestPerformance.Enabled`, as for any test.

## Duration checks, nightly run and stress script

**Pull-request CI** (D747, MFC-1125): the Windows job prints the 20 slowest tests (`--show-slowest-tests 20`), writes the xunit TRX files and runs `tools/Test-Budget.ps1` over them. The TRX files and the per-project summary (`test-durations.md`, also shown in the job summary) are uploaded as the `test-results` artifact of every run, red or green. The job times out after 20 minutes (MFC-1168: a slow runner took 1.5 times as long as usual and hit the earlier 12).

- **The budgets (D744):** a default-run test takes at most 5 s, unless it is in `tools/test-budget-allowlist.txt`; a project's wall time stays within 3.5 min (`Infrastructure.Tests`), 2.5 min (`Ui.Tests`) or 30 s (every other project). The allowlist holds one full test name per line (a trailing `*` matches a prefix), and it may only shrink: when a test gets fast, delete its line, and the script lists entries that are not slow any more.
- **Enforced at 30 s (MFC-1132):** CI runs `tools/Test-Budget.ps1 -Enforce`. A test's time is wall time in a run where every test project runs at once, so it swings with the load (in three runs only 1 test was over 5 s every time; 32 were over once). The job therefore fails only on a test over **30 s** (`-FailSeconds`; a 15 s limit failed the first CI run on trivial tests at 15-23 s) that is not in the allowlist, and the summary names it. A runner stall is not a slow test (MFC-1179): when the runner pauses, every test running then takes as long as the pause, in every project (one CI run had 4 ordinary tests at 44-73 s while only 7 tests finished in a minute). So a test over 30 s doesn't fail the run when, counting itself, at least 3 tests (`-StallTests`) from at least two projects, none in the allowlist, were over 30 s and running at the same moment; it is a warning, and the summary lists the stall. Over 41 CI runs the run-wide speed varied only between 0.8 and 1.2 times the usual, so budgets aren't scaled to the runner. A test between 5 s and 30 s, a project over its wall budget and a stale allowlist entry are warnings in the job summary: read them, and fix the test or mark it `[Large]`. The allowlist holds the tests that stay slow; never add a line for a new test. To check a run on your machine: `dotnet test --report-xunit-trx`, then `tools/Test-Budget.ps1` (add `-Enforce` to see the exit code, and `-WriteAllowlist` to rewrite the allowlist from the TRX files).
- **Shorter pauses (MFC-1217):** a pause of 12 to 22 s gives no three tests over 30 s, only one test that was running through it. So the script also looks for stretches of at least 10 s (`-PauseSeconds`) in which **no test finished in any project** while at least 3 tests (`-PauseTests`) ran right through them. It takes that time off each test that ran then, and a test over 30 s doesn't fail the run when the rest is 30 s or less; it is a warning, and the summary lists the pauses. A test over 60 s (`-PauseCapSeconds`) is never excused this way. A slow test alone, next to tests that keep finishing, or next to one other slow test still fails. The known limit: when three or more tests fill every busy thread and none ends for 10 s, it looks like a pause, so a slow test among them can pass with a warning, even if the others take only 10 to 30 s. After a change to the script, run `tools/Test-Budget.Tests.ps1`: it builds made-up TRX files for these cases and checks which of them fail the run.

**Nightly run** (D748, `.github/workflows/nightly.yml`): on weekdays at 02:00 UTC, and by hand (`gh workflow run nightly.yml`), it runs the Large tests, then the default suite 3 times in a row while a CPU burner keeps the runner at about 50 % load. There are no retries (D745) and it opens nothing by itself: when it is red, read the `nightly-results` artifact and file a `flaky-test` bug.

**Stress script** (D749, `tools/Test-Stress.ps1`): "passes N runs under load" in the Done-when line of a flaky-test bug means this script. It builds once, starts a CPU burner (`tools/CpuBurner.ps1`, one process per core at the chosen duty), runs `dotnet test --no-build` N times, several at once, and prints how many runs passed and which tests failed. It exits 1 if any run failed.

```powershell
tools/Test-Stress.ps1 -Project Infrastructure.Tests -Class '*JobRetentionTests' -Runs 20 -Parallel 4
tools/Test-Stress.ps1 -Project Ui.Tests -Method '*Menu_Opens*' -Runs 10 -Load 70
tools/Test-Stress.ps1 -Runs 3 -Parallel 1                      # the whole default suite 3 times, as the nightly run does
```

  - `-Project` takes a short name (`Infrastructure.Tests`) or a path; `-Class`, `-Method` and `-Filter` (raw `--filter-*` options) narrow it. `-Load` is the machine's CPU load in percent (default 50; 0 = no burner). `-Parallel` defaults to 2 for a class or method and 1 for a whole project or suite. `-Configuration Release -NoBuild` skips the build.
  - **It honours the full-run lock** (`D:\Development\GitHub\mfc-notes\testing\full-run.lock`, or the file in `$env:MFC_FULL_RUN_LOCK` or `-LockFile`): a lock younger than 20 minutes makes it wait, at most 30 minutes, and it removes the lock when it ends. On CI there is no lock.
  - Each run has its own folder with `output.log`, `error.log` and the TRX under `artifacts/stress/<time>` (git-ignored). The burner stops with the script, also when you press Ctrl+C.
  - Run it for a test that only fails in the full run, and for the proof that a flaky-test fix holds: 20 runs at 4 in parallel under 50 % load is a good start.

## Timing tests and parallelism

xunit runs the classes of a test project in parallel, so a test with a time budget competes with every other test for the CPU.

- Avoid asserting on elapsed time. Wait for the condition instead (see [Waiting in tests](#waiting-in-tests)), and assert on order or counts.
- When a time budget is the point of the test (a latency or contention check), put the class in the non-parallel collection (`[Collection(TimingTestsCollection.Name)]` in `Infrastructure.Tests`; define one per test project that needs it, with `DisableParallelization = true`), so it runs alone within its project.
- **A bound on how fast the code runs is asserted only with `MFC_PERF_TESTS=1`** (MFC-1025). Test projects run in parallel with each other, and other builds and test runs share the machine, so no collection makes such a bound reliable in a plain `dotnet test`. Guard it with `if (TestPerformance.Enabled)` (`Testing/Timing`), keep every correctness assertion of the test unguarded, and write the measured time to the test output. Run the bounds on their own (see [Opt-in tests](development-workflow.md#opt-in-tests)).
- A bound that checks behaviour rather than speed (a cancel or stop doesn't wait for work that takes a minute) stays in every run, set well below what the wrong behaviour would take (at most half of it, or a hang); its tight value goes behind `TestPerformance.Enabled` too.
- A test that passes alone and fails in the full run is a bug in the test. Don't re-run until green. To find such tests, run the full suite several times while the CPU is busy (another `dotnet test`, or a CPU burner).

## Waiting in tests

A test never sleeps to "let things happen" (D740). It waits for the real effect, holds work with a gate, or moves a fake clock. A fixed `Task.Delay` or `Thread.Sleep` is too short on a loaded CI runner and wastes time everywhere else, and it is the main cause of flaky tests here (families A and B in MFC-1122).

**Wait for a condition: `TestWait.UntilAsync`** (`Testing/Timing`). It polls (1 ms, doubling up to 50 ms), times out after 30 s (`TestWait.DefaultTimeout`; every timeout is ×3 when `CI=true`), stops when the test is cancelled, and fails with a `TimeoutException` that describes the last state it saw. Don't write your own polling loop or `WaitFor…` helper.

```csharp
// In-memory state: a quick, non-blocking check, and what was seen when it fails.
await TestWait.UntilAsync(() => handler.Calls.Count == 2, () => $"2 handler calls, saw {handler.Calls.Count}");

// A store or anything async: probe a value, say when it's right, describe the last one. Returns that value.
var job = await TestWait.UntilAsync(
    token => bed.Library.Jobs.GetJobAsync(jobId, token),
    job => job!.State == ProcessingJobState.Paused,
    job => $"the job to be Paused; it's {job!.State}");

// A long but moving process: the timeout counts from the last change of the probed value, so only a stall fails.
await TestWait.UntilAsync(token => jobs.CountPendingAsync(token), pending => pending == 0, pending => $"no pending work; {pending} left", TimeSpan.FromSeconds(60), restartOnChange: true);
```

- Wait for the **real effect**, not a proxy: the row written, not the counter raised before the write; the command finished, not "can execute" while it is skipped when busy.
- Never block in a condition (`.Result`, `.Wait()`, `GetAwaiter().GetResult()`): use the async overload.
- The timeout is a budget for a healthy run, not a speed check. Pass a longer one only when the work is known to be slow; pass a shorter one only to test a failure path.
- Domain waits that several tests share (a job reaching a state, the import queue draining) live once in the test bed or a shared helper, built on `TestWait`.

**Fix an order with a gate.** To act while work is in progress, or to read state before it finishes, hold the work on a `TaskCompletionSource` (always `TaskCreationOptions.RunContinuationsAsynchronously`), act, then release it:

```csharp
var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var handler = new TestStageHandler("stage", ResourcePool.Cpu, async (_, token) =>
{
    started.SetResult();
    await release.Task.WaitAsync(token);
});
// … enqueue …
await started.Task.WaitAsync(TestWait.Scale(TestWait.DefaultTimeout), Token);  // the work is running now
scheduler.Pause();                                                              // act while it runs
release.SetResult();
```

**Wait for the state you need, not for a sign that comes before it** (MFC-1219). Each of these passes on an idle machine and fails when a thread stalls at the wrong moment:

- *A "started" signal is early.* `TestStageHandler.Started` is set before the handler's delegate runs its first line. If the test needs something the delegate does (a registered callback, a taken lock), signal it from the delegate, after that line.
- *A "done" signal is early too.* When the code sets several values one after another, or raises an event after it changed the state, wait for the last of them, then assert the others.
- *Work that ends by itself may end before the test acts.* To pause, cancel or inspect work while it runs, hold it on a gate or `TestWait.NeverAsync(token)`. End that wait in the test's cleanup too, or a failed test hangs there.
- *A real timer in the code under test* (a grace period, a batch delay) may fire during a stall. Give the code a `ManualClock`, also when the test never advances it.
- *A state that passes by itself* (a short clip that is playing) can be over before the test looks. Wait for what it leaves behind (the frame count, the end), or record the changes.

To prove such a fault, hold the code at that point for longer than the limit, with a temporary delay: the old test must fail and the fixed one pass. Stress runs rarely hit the moment.

**Move time with `ManualClock`** (`Testing/Timing`), the one fake `TimeProvider`. Its time and its timers (including `Task.Delay(delay, timeProvider, token)`) move only on `Advance(time)`, or `Tick()` (one second on, returns the new time, for distinct timestamps). Timers fire on the advancing thread, in due order. There is no auto-advance. When the code arms its timer on another thread, wait until it has before you advance, or the advance comes first:

```csharp
var clock = new ManualClock(LibraryTestBed.Start);
// … start the code under test with clock …
await TestWait.UntilAsync(() => clock.ActiveTimerCount > 0, () => "the retry delay to be armed");
clock.Advance(RetryDelay);
```

`GetTimestamp` and `GetElapsedTime` follow the fake time as well. Product code that still uses a fixed delay or `TimeProvider.System` can't be driven this way (D741); its tests wait on a condition with `TestWait`. Ui view models use `UiTimer` (`Ui/UiTimer.cs`), a `DispatcherTimer` replacement on the injected `TimeProvider`: give the view model the `ManualClock`, and in a `TestApp.RunAsync` body `Advance` runs the tick at once, on the UI thread (a clock firing on another thread posts the tick to the dispatcher, so call `Dispatcher.UIThread.RunJobs()`). A view model that owns a `UiTimer` is `IDisposable`; after `Dispose` or `Stop` no tick runs. A Ui test that leaves a `UiTimer` running on the system clock fails (MFC-1176): the assembly's `UiTimerLeakCheck` attribute checks after each test, or, while a `TestServices` container is alive, after the container is disposed, names the timers' tick handlers and stops them. Give the code under test a `ManualClock`, or dispose what owns the timer.

**Prove that something did *not* happen** without sleeping:

- Advance the fake clock past the moment it would have happened, then assert (`clock.Advance(debounce - TimeSpan.FromMilliseconds(1))`, assert nothing yet; `clock.Advance(TimeSpan.FromMilliseconds(1))`, assert it now).
- Or wait for a later event that must come after it, then assert: enqueue a second job behind the first and wait for the second to finish, then assert the first never ran its stage; or let a watcher report a marker file created after the change that must be ignored.
- A bare "wait a bit and check nothing changed" proves nothing on a slow machine; if no clock or later event exists, the product timer needs to become injectable first.

## Banned APIs

The test projects and `src` reference `Microsoft.CodeAnalysis.BannedApiAnalyzers` (D746, MFC-1132). A banned call is **RS0030, an error**, so the build fails. The lists are `tests/BannedSymbols.txt` (every project under `tests/`, `MediaFileClassifier.Testing` included) and `src/BannedSymbols.txt`; each line carries the message that tells you what to use instead.

| Banned | Where | Use instead |
|---|---|---|
| `Thread.Sleep` | tests and `src` | `TestWait.UntilAsync`, a gate, or `ManualClock` |
| `Task.Delay` without a `TimeProvider` | tests and `src` | `Task.Delay(delay, timeProvider, token)` on the injected clock; `TestWait.NeverAsync(token)` for a fake that hangs until cancelled |
| `DateTime.Now`/`UtcNow`, `DateTimeOffset.Now`/`UtcNow` | tests | the time of a `ManualClock` (`clock.GetUtcNow()`, `Tick()`) |
| `TimeProvider.System` | tests | a `ManualClock` |
| `SqliteConnection.ClearAllPools` | tests | `Pooling=False`, or `bed.ReleaseConnections()` (D743) |
| `Directory.Delete` | tests | `TemporaryFolder.Delete` / `Dispose` (D751) |

**Suppressing.** Prefer fixing the call. A suppression is a `#pragma warning disable RS0030 // <reason>` and the comment is required: it names why the call is right here and a Jira key or D-number.

- *The shared helpers that implement the rule* suppress the single call, with `#pragma warning restore RS0030` after it: `TestWait` (its real clock) and `TemporaryFolder` (`Directory.Delete` and its retry back-off); `ManualClock` needs none.
- *A leftover* is suppressed for the whole file with a pragma on the first line, naming the reason and key. Today's leftovers: LibVLC native-clock delays (`LibVlcPreviewPlayerTests`), the real-clock folder watching flow (D760), simulated stage work in job tests (D756), load pacing, a perf loop and a negative check (MFC-1127, MFC-1128 left waits), and about 85 files that read the wall clock as test data or hand the real clock to the code under test (MFC-1137 burns them down). A new test does not add to that list.
- In `src`, a `Task.Delay` that cannot take a `TimeProvider` (a native clock, the Debug-only `--smoke` runner) is suppressed the same way, with its reason.
- `DispatcherTimer` is not banned, but view models use `UiTimer` (D763); the two code-behind timers in `NavigationPanelView` and `LibraryEmbeddedSectionView` stay (D764).

## Composition tests (full DI)

Unit tests with fakes can't see a broken container. Each head (Desktop, and Android when it gets one) needs **at least one test that builds the real container** with every module (`TestServices.Build(fullStack: true)`, the desktop composition with the job system, media pipeline and AI providers) and resolves and runs a real flow, such as `CreateLibraryFlowTests`. Add a new module to `TestServices` and nowhere else.

**The DI-cycle rule.** A cycle between singletons doesn't always throw. When two threads resolve it at once (the job system resolves on the thread pool), it deadlocks, and the run hangs. Only full-DI tests can see this. So:

- Nothing the AI providers depend on takes `ISettingsStore`, or anything library-scoped, in its constructor. Resolve it lazily instead; see `SettingsHardwareOverrides`.
- The cycle found in MFC-101 was `SettingsStore → OpenLibrarySettingValues → LibrarySession → JobSystem → analyzers → Siglip2EmbeddingProvider → IHardwareOverrides → ISettingsStore`.

## View models that post to the UI thread

A view model that calls `Dispatcher.UIThread.Post(...)` in its constructor is hard to test. Post the first refresh only when the optional dependency (for example `IModelAvailability`) is non-null. Tests pass null and call `RefreshAsync()` themselves; the full-DI tests exercise the real wiring. See `ModelBannerViewModel`.

## Settings stores

`InMemorySettingsStore` and `SettingsStore` don't raise `Changed` when the stored value doesn't change, including writing the default again. Count the expected events accordingly.

## Temp folders

- Use `TemporaryFolder` (an `IDisposable`, deletes with retries for about a second because SQLite and the OS release files late) or `TemporaryLibrary`. Never write under the repository, and never hand-roll `Directory.Delete` loops.
- Each test creates its own folder; tests never share one.
- Tests never call `Directory.Delete`. To remove a folder or symbolic link as a step of a scenario, call `TemporaryFolder.Delete(path)` (retries, tolerates a folder that is already gone). Cleanup is `TemporaryFolder.Dispose` or `TemporaryLibrary.Dispose`, which retry and never throw on a file Windows releases late.

## Test libraries (template copy) and SQLite pools

- `LibraryTestBed.CreateAsync()` copies the files of one migrated, empty library (`LibraryTemplate`, built once per test process, lazily and thread-safe, from the real `LibraryStore`) into the test's own folder and opens it. This keeps the per-test floor near 50 ms instead of 250 ms (MFC-1124, D742). Each test still has its own library; nothing is shared, and the template is never opened by a test.
- Tests of schema, migration and the store itself create from scratch (`TemporaryLibrary.Create` / `Reserve`, or `LibraryTestBed.CreateAsync(loggers)`, which creates with the logger factory so creation is logged).
- No test touches process-wide state (D743). `SqliteConnection.ClearAllPools()` is not used: it clears every parallel test's pool. `TemporaryLibrary.OpenConnection()` uses `Pooling=False`, so it needs no clearing. After a test opens the database through its own `LibraryConnectionFactory` (e.g. to migrate it back a version), call `bed.ReleaseConnections()`, which clears only that file's pool.

## Real-app checks (UI smoke tool)

Headless tests keep no real pixels and skip native parts (LibVLC, the GPU renderer). For UI work, also run the real app from a script and look at its screenshots (MFC-1006). The tool is part of the Desktop app in **Debug builds only**:

```powershell
dotnet run --project src/MediaFileClassifier.Desktop -- --smoke tools/ui-smoke/sample.smoke --out artifacts/ui-smoke
```

- **Isolation.** Each run uses a new app-data folder, `%TEMP%\MediaFileClassifier-smoke\<script>-<time>` (or `--data-dir <empty folder>`), never `%LOCALAPPDATA%\MediaFileClassifier`. Runs leave it there; nothing is deleted.
- **Output.** PNGs and `smoke-report.txt` go to `--out` (default: `<data folder>\shots`). The report lists every step with its time, then the result, the screenshot folder and the log folder (`<data folder>\logs`).
- **Exit code.** 0 when every step passed and nothing failing was logged; 1 when a step failed, or when an error or any Avalonia warning (binding warnings included) was logged, also while the app shut down; 2 for a bad script or option. The app's own warnings don't fail a run.
- **Capture.** `PrintWindow` with full content gives the composed pixels of the window's client area, so natively drawn content shows. If it fails or comes back black, the tool falls back to Avalonia's `RenderTargetBitmap`, which only has what Avalonia draws; the report says which one (`window` or `render`). Popups and dialogs are separate windows and don't show (`popup-shot` captures an open flyout, drop-down or the search popup under the search box). It needs a signed-in desktop session, so it doesn't run in CI.

**Published builds.** `--data-dir <folder>` works in every build, not only with `--smoke`: the app then keeps its settings, logs, cache and models in that folder instead of `%LOCALAPPDATA%\MediaFileClassifier` (MFC-1024). Use it to run a published Release build on a throwaway folder.

A script has one step per line; `#` starts a comment line. Paths are relative to the script's folder.

| Step | What it does |
|---|---|
| `library sample [timeout]` | Copies a few files from `tests/SampleMedia` (still images, `gif-animated.gif`, `webp-animated.webp`, two videos) into the data folder, creates a library and adds the folder through the app's own commands, then waits until all items are in and no jobs are pending (default 2 min). |
| `library open <folder>` | Opens an existing library folder. |
| `library import <n> [timeout]` | Adds a folder with n copies of a sample image and goes on while its import runs; fails if the import has ended already. It counts the library's items, so a search, filter or scope left active doesn't matter. |
| `library switch <name>` | Opens the library of that name in the run's own folder (`Smoke sample` after `library sample`), or creates it, whatever is running. |
| (after every `library` step) | A first-run setup wizard still on screen is skipped, so the script sees the library. A script that tests the wizard does so before its first `library` step. |
| `window <w>x<h>` | Sizes the main window, e.g. `window 1400x900`. |
| `select <file name>` | Selects the item with that file name, as a click does. |
| `command <id>` | Runs an app command by ID, e.g. `view.details-expanded`, `view.theme-dark`, `item.open` (see `CommandRegistry` and the `*Commands` classes). Fails if it's disabled. |
| `focus <control>` | Focuses a control by `x:Name` or type name, e.g. `focus SearchBox`; a control of the open dialog or settings window is found by `x:Name`. |
| `scroll-to <control>` | Scrolls the control with that `x:Name` or type name into view in its scroll viewer, e.g. `scroll-to TagInput` for a panel longer than the window. |
| `key <gesture>` | Presses a key on the focused control, e.g. `key Space`, `key Ctrl+2`, `key Ctrl+Shift+F`. When the control has a matching key binding (`KeyBindings`), the step runs its command instead, because Avalonia runs bindings only for real input. Bindings of its parents are not run. When Windows has taken the keyboard focus off the window (another one was activated), the control that had it gets it back first. |
| `type <text>` | Types text into the focused control. |
| `pointer down\|move\|up <control> <x> <y> [Ctrl\|Shift]` | Presses, moves or releases the left mouse button at that point from the control's top left corner, without moving the real pointer, e.g. a selection rectangle: `pointer down Scroller 6 30`, `pointer move Scroller 420 260`, `shot dragging`, `pointer up Scroller 420 260` (MFC-212). `pointer hover <control> <x> <y>` moves with no button down, e.g. to rest on a tile for its preview (MFC-496). |
| `wait <duration>` | Waits, e.g. `wait 500ms`, `wait 2s`. |
| `wait-for <condition> [timeout]` | Waits for `idle` (no pending jobs), `items <n>`, `visible <control>` or `hidden <control>` (by `x:Name` or type name), `dialog-visible <control>` (in the newest dialog, e.g. a confirmation opened from the settings window), `dialog`, `no-dialog`, `popup` or `no-popup`; default 30 s. |
| `shot <name>` | Saves `<name>.png`. |
| `notify <severity> <text> [\| <command> <button>]` | Raises a notification (`info`, `success`, `warning` or `error`), with an optional lasting button. All but `info` are kept in the notification history, e.g. `notify warning Import failed \| view.toggle-status-bar Show`. |
| `hide-window`, `show-window` | Hides the main window as closing to the tray does (a script run has no tray icon), and shows it again. |
| `seed-duplicates` | Gives the first four items two shared content hashes and groups them, so the library has two Open duplicate groups (E12-S05): the library information window shows them, and the Has duplicates filter keeps those four items. |
| `nav <key or label>` | Picks a navigation entry by its key (or its label, e.g. a collection's name), as a click does, e.g. `nav duplicates` or `nav favorites` (E12-S05-T03). Fails for an unknown key. |
| `seed-visual-duplicates` | Gives the first two images perceptual hashes two bits apart and checks them, so the library has a visual near-duplicate group (E12-S02) for the Duplicates view. |
| `seed-custom-fields` | Creates the fields Event (choice), Rating, Source (text) and Distance (number, km) with values on the first four items, and a deleted field Remarks, for the Custom fields dialog (`start library.customFields`; E07-S06). One Source value isn't a number, so changing Source to Number doesn't fit. |
| `seed-history <edits> <days> <file name>` | Gives the item that many title edits dated that many days ago, so the History tab has older pages and a shorter history period has entries to delete. |
| `seed-runs differ\|agree\|staged <file name>` | Applies two completed describer runs to the item, as the analysis does (that otherwise needs the AI model), keeping the first as its previous run, so Details offers Compare AI runs (E08-S06). `differ` changes the title, description, objects and tags between the runs and gives the title a user edit; `agree` gives both runs the same results; `staged` is `differ` with the second run staged (E08-S06-T03). The item is marked Indexed, so it is in the review and New suggestions queues. Seed before selecting the item. |
| `seed-analyzed <file name>` | Marks the item as indexed for search now, as an analysis does (that otherwise needs the AI model), so a raised frame limit can offer to analyze it again (MFC-1246). |
| `seed-keyframes <file name>` | Samples the item's video or animation and stores its keyframes and their pictures, as the analysis does (keyframes otherwise need the AI model). The item's details must be reloaded to show them: select another item, then this one. |
| `details-tab overview\|technical\|transcript\|history` | Opens that tab of the details panel for the shown item (the tab strip can't take the focus); fails when the tab isn't offered for the item, e.g. Transcript for an image (E06-S09-T06). |
| `seed-transcript speech\|nospeech\|noaudio <file name>` | Stores what the transcript analyzer stores for the video: an English transcript of six lines, or the no-speech or no-audio result, as the analysis does (that otherwise needs FFmpeg and a Whisper model; E06-S09-T06). Reload the details (select another item, then this one) to show the Transcript tab. |
| `seed-match <video> <image>` | Stores vectors of a small smoke model for a video with seeded keyframes and for an image, so that `item.find-similar` from the image finds the video at its last keyframe (E09-S06-T03): the match bar and the best keyframe show when the video is then selected. |
| `click-match-row <label>` | Does what a click on that row of the details panel's "Why it matched" card does, e.g. `click-match-row Description`: scrolls the editor field to the view and focuses it; fails without such a row or for a row with no field (MFC-1181). |
| `gallery dark\|light` | Shows the shared 1.7.0 UI pieces (new icons, highlighted text, FFmpeg link, state pages) in a window of their own in that theme and saves `gallery-<theme>.png` (MFC-1171). |
| `seed-confidence <file name>` | Stores one AI run for the item with confidence scores (a low title, a high summary, an unscored description, tags that are low, high, medium and unscored), as a scoring provider would; no describer reports scores yet. Reload the details (select another item, then this one) to show them (E08-S05). It also marks the item Indexed, so it is Unreviewed in the review queue (E08-S01). |
| `choose-keyframe <n>` | Chooses the n-th keyframe in the preview's strip (from 1), as a click does. |
| `backup-folder <folder>\|default` | Sets the open library's backup folder, as Change… does; `default` is the suggested one. A folder on a drive that isn't there makes the next backup fail (MFC-368). |
| `setting <key> <value>` | Sets a registered setting through the settings store, e.g. `setting appearance.showFileNames false`; the value is JSON (`true`, `3`) or plain text for a choice or text setting. Fails for an unknown key or an invalid value. |
| `save-as <file name>\|off` | Answers the Save dialog (D928: the export dialog's Export… opens it) with that file in `<data folder>\exports`, since a script can't drive the system dialog; `off` brings the real one back (MFC-476). |
| `open-file <file name>\|off` | Answers the Open dialog with that file of `<data folder>\\exports`, e.g. a package `save-as` wrote, for the import dialog (MFC-494). `open-file latest-backup` answers with the newest backup the run made (MFC-193). |
| `block-backups` | Puts a file where the open library's backups folder belongs, so a backup fails (MFC-494). |
| `overdue-backup <interval> <keep>` | Turns on the open library's automatic backups (`Daily`, `Weekly` or `Monthly`) with a last backup 60 days ago, and shortens the wait to a second, so one starts right away. Change the interval to make the next one overdue (MFC-368). |
| `expect-backups <automatic> <manual>` | Waits up to 30 s until the open library's backup folder holds this many automatic and manual backups, by their info parts (MFC-368). |
| `activate-search-model` | Makes the model that has stored vectors (after `seed-match`) the library's active search model, as the first analysis does, so the export dialog's Active row has a model (MFC-476). |
| `start <id>` | Runs an app command without waiting for it, for a command that opens a modal dialog, e.g. `start item.remove`. |
| `dialog-click <button>` | Clicks a button of the open dialog, by its `x:Name`, its text or the start of its accessible name before a comma (a row of the collection picker), e.g. `dialog-click Remove`; a radio button is checked (MFC-830) and a check box is toggled (MFC-144). Fails if it's disabled. |
| `dialog-key <gesture>` | Presses a key on the open dialog's focused control, e.g. `dialog-key Tab`; the report names the control that had the focus (MFC-131). |
| `dialog-focus <control>` | Fails unless the open dialog's focus is on the control with that `x:Name` or type name, e.g. `dialog-focus CancelButton`: a dialog focuses its first input or default button when it opens (MFC-1012). |
| `popup-key <gesture>` | Presses a key on the focused control of the open popup (a flyout, a context menu or a combo drop-down), e.g. `popup-key Tab`; the report names the control that had the focus. A drop-down open inside a flyout is the open popup. `key` goes to the main window's focused control, which is not in the popup (MFC-1013). |
| `popup-type <text>` | Types text into the focused text box of the open popup, e.g. a filter in the Filters panel (MFC-521). |
| `popup-shot <name>` | Saves `<name>.png` of the open popup, including a menu opened by the two steps below. |
| `main-menu <group>[ > <submenu>]`, `main-menu close` | Opens a main menu group by its ID, e.g. `main-menu library`, or a submenu by its resource key, e.g. `main-menu library > Menu_Maintenance` (MFC-1259). A submenu is a popup of its own, so `popup-shot` shows only it. |
| `context-menu <control or entry label>`, `context-menu close` | Right-clicks a control by `x:Name`, e.g. `context-menu Scroller` for the tile menu of the selected items, or a navigation entry by its label, e.g. a folder (MFC-1259). |
| `dialog-type <text>` | Types text into the open dialog's focused text box, e.g. a typed confirmation (MFC-122). |
| `dialog-size <w>x<h>` | Sizes the open dialog or settings window, e.g. to show a long page whole (MFC-133). |
| `dialog-scroll <control>` | Scrolls the open dialog until the control with that `x:Name` is in view, for a page longer than the window, e.g. `dialog-scroll FindDuplicatesButton` (MFC-830). |
| `dialog-shot <name>` | Saves `<name>.png` of the open dialog. While no dialog is open, the guide window (`command help.guide`) is the dialog for this and the other `dialog-` steps. |
| `dialog-select <folder>` | Selects the folder with that name in the open folders dialog's list, as a click does (MFC-124). In the settings window it selects a sidebar category by its ID, e.g. `dialog-select Library` (MFC-133). |
| `drag-over on|off` | Shows or hides the drop overlay as dragging over the window does (MFC-125). |
| `force-busy create\|open on\|off` | Shows or clears the busy state of the open create-library dialog (`create`) or of opening a library (`open`, on the welcome screen), which are over in milliseconds on a fast machine (MFC-1161, MFC-1162). |
| `drop <items>` | Copies those sample files, and a folder with two files for `folder:<name>`, to `<data folder>\dropped` and runs the drop path with them, as dropping from File Explorer does; not awaited, since a folder opens the folders dialog (MFC-125). |
| `import-files <files>` | Copies those files from `tests/SampleMedia` to `<data folder>\picked` and imports them as picked files, without waiting for the result message (MFC-124). |
| `capability <name> on\|off` | Turns a capability on or off: `video-playback`, to see the default-app fallback (D026), or `heic` or `avif`, to see the notice about missing Windows extensions (E03-S08; only the flag changes, pictures are still decoded). |
| `damage-library` | Backs up the open library's database as a migration backup, then writes garbage over an index page and opens the library again, so the integrity check finds damage (MFC-121). |
| `unplug-folder` | Moves the sample library's folder (`<data folder>\media`) away, as unplugging its drive does, and checks the folders, so its items show Offline (E14-S07). |
| `plug-folder` | Moves it back and raises a volume event, as plugging the drive in does; the live check brings the items back about 1 s later (E14-S07-T04). |
| `seed-activity` | Adds six activity events over a few days (a rescan, a bulk edit, a warning, an error, an import, a folder), so the activity log window has something to show (E15-S04). Open the window with `command view.activity-log`, then `dialog-shot`. |
| `seed-review <count>` | Adds that many pairs of made-up items without files, and an import report whose package has the first of each pair as a look-alike of the second, so Merge all has thousands of rows to merge (MFC-1202). |
| `seed-crash` | Builds a crash report from this run's log, saves it to `logs\crash-reports` and shows the crash card, as the next start after a crash does (a crash ends the process, so it can't be scripted; E19-S08). |
| `swap-drive` | Stores another volume identity for every folder of the open library and checks the folders, so they're Offline with another drive at their roots, as after cloning a drive to a new disk; the folders dialog offers "Use this drive" (MFC-1051). |
| `folder-mode <mode>` | Sets every folder of the open library to that monitoring mode (`Auto`, `Watch`, `Poll` or `Manual`) through the mode command, as the mode picker will (MFC-139). |
| `drop-collection <name> > <target>` | Runs the drop of a collection on another one, or on the Collections header with `> top`, as the end of a drag in the tree does; fails when the drop is refused (E11-S04-T02). `drop-collection-refused` is the same but passes only when it is refused, and prints the reason. |
| `expand <entry label>` | Expands a navigation entry, e.g. a collection with sub-collections. |
| `entry-action <entry label> > <action label>` | Starts an action from a navigation entry's context menu, such as `Trips > New sub-collection…`; not awaited, so the dialog steps can drive what it opens. |
| `drop-on <entry label>` | Runs the drop of the selected items on a navigation entry, as the end of a drag from the grid does (a real drag can't be scripted), e.g. `drop-on Wedding` adds them to that collection; fails when the entry takes no drop (E11-S02-T03). |
| `drop-reorder <index>` | Drops the selected items at an insertion index of the open collection's manual order, as the end of a drag in the grid does: 0 is before the first item, the item count is after the last; fails when the results can't be reordered (E11-S03-T02). |
| `allow-error <logger>` | Errors logged by that logger (its full type name) no longer fail the run, e.g. the integrity check's report of the damage. |

`tools/ui-smoke/sample.smoke` covers browsing, the details panel, an animated GIF and WebP, and a video; `tools/ui-smoke/keyframe-strip.smoke` the keyframe strip and the fallback (it opens the sample video in the default app); `tools/ui-smoke/library-maintenance.smoke` the regenerate thumbnails dialog, the integrity report and a backup restore; `tools/ui-smoke/offline-items.smoke` offline items in the grid, the list and the details panel, and a reconnected drive; `tools/ui-smoke/activity-log.smoke` the activity log window in both themes, with keyboard filtering. Write a short script of your own for the screen you changed, keep screenshots to the few that show it, and view them scaled down.

### Windows notifications

Windows shows notifications only for an app it knows, so a Debug build registers a test identity of its own, "Media File Classifier (dev)" (D1352):

```powershell
$app = 'src/MediaFileClassifier.Desktop/bin/Debug/net10.0-windows10.0.22000.0/MediaFileClassifier.Desktop.exe'
& $app --windows-notifications test --data-dir D:\Throwaway    # sends a sample after 8 seconds; a click opens the app on that folder
& $app --windows-notifications --data-dir D:\Throwaway         # the app sends its own
& $app --windows-notifications demo --data-dir D:\Throwaway    # every 15 seconds a made-up result, then a made-up problem
& $app --windows-notifications remove                          # removes the shortcut, the registration and the notifications
```

- Always give `--data-dir`: without it a click opens your own settings.
- With `demo`, put the window in front, behind another one or in the tray to see where each kind appears (E15-S03-T02). Results made while the window is hidden only go into the history.
- Use a PowerShell opened from the Start menu. Below a packaged app, such as the Claude desktop app, the registry and new AppData folders are private to that app, and Windows doesn't find the registration (MFC-1243).

## Pull requests

The PR body has a concise **Tests added** table: *Test class / test*, *What it covers*, *Case* (happy path, edge, failure). Group parameterised cases in one row. A refactor with no new tests says "none; refactor only" and lists what moved in a *Moved helpers* table.
UI changes also attach the key screenshots from a real-app check (above).
