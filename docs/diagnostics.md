# Diagnostics and crash reports

E19-S08 (MFC-168), decisions D851–D855. Reports stay on this computer: nothing is uploaded or sent.

## Unclean-exit detection (D851)

A native crash (the DirectML case), a killed process or a power cut never reaches the managed exception handlers in
`Desktop/Diagnostics/GlobalExceptionHandlers.cs`, so a crash is detected on the next start instead:

- At startup, `Program.Main` creates a `FileRunMarker` (`IRunMarker`) and calls `Begin`: it writes
  `running\<process id>-<guid>.json` in the app data folder (start time, version, process ID and start time) and looks
  for markers of earlier runs.
- A marker whose process is no longer running (the ID alone isn't enough: the start time must match too) is an
  **unclean exit**. Markers of other app windows that are still running are left alone, so two windows side by side
  never see each other as crashed.
- **Every clean exit calls `IRunMarker.MarkCleanExit()`**, which deletes this run's marker. `Program.Main` does it after
  the window closed and the host stopped, and after `--benchmark`. A startup failure keeps the marker on purpose.

> **Auto-update (E19-S05):** the restart that applies an update is a clean exit. Call
> `IRunMarker.MarkCleanExit()` (from DI) right before `UpdateManager.ApplyUpdatesAndRestart` or any other exit path you
> add, or every update would offer a crash report. Calling it twice is harmless.

The wording is always "The app didn't close properly last time", never "crashed", because a power cut looks the same.

## The crash card (D852, D855)

After the main window is up and the startup's attempt to open the last library ended (`LibraryShell.Started`),
`CrashReportPresenter` sends `PrepareCrashReportCommand`:

1. Saved reports older than 30 days are deleted (`crash-*.txt` in `logs\crash-reports`, nothing else).
2. If there was an unclean exit and Settings › General › "Offer a crash report after a crash"
   (`diagnostics.offerCrashReport`, on) is on, the report of the newest one is built from the log entries between
   that run's start and this run's start, saved as `logs\crash-reports\crash-<yyyyMMdd-HHmmss>.txt`, and the card shows
   once (`CrashReportViewModel` on the shared `OverlayCardHost`).
3. The markers are cleared either way (`IRunMarker.Acknowledge`), so each event is offered once. With the setting off,
   no card shows and no file is written.

The viewer shows exactly the text that Copy and Save… use. "Report on GitHub" opens
`https://github.com/Raynir/media-file-classifier/issues/new` with nothing in the address; the user pastes the report.

`--simulate-crash` (Debug builds) throws on the UI thread and then on a background thread, which ends the process like a
real crash, so the next start shows the card.

## Report contents and redaction (D853)

`DiagnosticsReportBuilder` writes: app version and commit, Windows version, architecture and runtime, a hardware summary
(processors, memory, GPUs, execution provider), the last-run line (or "Diagnostics collected …"), a line saying names
and paths were removed, and the last 200 log lines, redacted. Nothing else: no settings, file lists or library statistics.

Since E19-S08 the log writes every string value in double quotes (`{Message}` in the output template, not
`{Message:lj}`), so redaction knows where a path or a name ends. `ReportRedactor` then, per line:

| In the log | In the report |
|---|---|
| the user's profile folder | `%USERPROFILE%` (well-known folders such as `Pictures` and `AppData` are kept) |
| a library folder (open or recent) | `<library>`, `<library 2>` … (its own parts such as `thumbnails` kept) |
| the app's data folder | `<app data>` and the rest of the path as is (only app-made names) |
| program folders (install folder, .NET, Windows, Program Files) | kept |
| any other rooted path, quoted or not | `<folder N>` and `<file N>.ext`, the same name keeping its number |
| a quoted file name without a folder, with a media, sidecar, document or archive extension (a setting key such as `appearance.theme` or a version is kept) | `<file N>.ext` |
| a quoted value with a backslash but no root | `<path N>` |
| library, collection, tag and saved-search names (open library and recent libraries); folders are paths, redacted above | `<name N>`, whole words, case ignored |
| recent and saved search text | `<search text>` |
| a quoted value after "library", "collection", "tag" or "saved search" | `<name N>` |
| the Windows user name and computer name | `<user>`, `<computer>` |

An unquoted path (older log lines, exception messages) has no clear end: its last part runs to its file extension, or
for a folder to the next punctuation, so it may swallow a few words, never leave any. Names of one character or of
digits only are not masked. The time, level and source of each entry are never masked.

## Copy diagnostics (D854)

Help › Copy diagnostics (`help.copy-diagnostics`, `HelpOrder.CopyDiagnostics`) sends `CollectDiagnosticsQuery`: the same
report with the last 200 lines of the current log, onto the clipboard, and the toast "Diagnostics copied. Names and
paths have been removed." It shows even while informational notifications are off (`Notification.AlwaysShow`), as the
only sign the click worked. A failure shows an error toast with Open log folder.
