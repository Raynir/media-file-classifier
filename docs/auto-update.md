# Auto-update

E19-S05 (MFC-165), decisions D837–D842 and D865, plus DNEW-1 to DNEW-3 of the Story's PR. The app updates itself from
GitHub Releases with Velopack (D830). Nothing is applied while the app runs, and nothing is installed without the
user's click.

## What runs where

| Part | Project | Job |
|---|---|---|
| `IAppUpdater` | `Infrastructure.Abstractions/Updates` | Check, download, release notes, apply after exit. |
| `VelopackAppUpdater`, `ChannelGithubSource` | `Desktop/Updates` | The Velopack implementation. |
| `SimulatedAppUpdater` | `Desktop/Updates` | A fake release for the real-app check (Debug only, `--simulate-update`). |
| `UpdateService` | `UseCases/Updates` | Schedule, announcements, download state, skipped version, apply after exit. |
| `UpdateRestart` | `Ui/Updates` | Restart now, wait for the jobs, pause the jobs. |
| `UpdateViewModel`, `UpdateStatusSegment`, `UpdateCommands`, `UpdatePresenter`, settings sections | `Ui/Updates` | The card, the status bar segment, Help entries, the toasts, Settings › Updates. |
| `UpdateExit` | `Desktop/Updates` | The last step of `Program.Main`: clean exit, then apply. |

## When the app checks (D837, D841)

`UpdatePresenter` calls `UpdateService.Start()` once the main window is up and the last library was opened (D837), so
the check never delays the first screen. `Start()` checks at once, then a timer looks every hour and checks when
24 hours have passed since the last **successful** check (`updates.lastCheckedAt`). The hourly look, not a 24-hour timer,
makes a computer that slept check soon after it wakes.

- Settings › Updates › "Check for updates automatically" (`updates.checkAutomatically`, also in the first-run privacy
  step, D850) off: no automatic check. Turning it back on checks if one is due. Help › Check for updates still works.
- A failed automatic check is only logged; the next hourly look tries again. A manual check shows the failure with Retry.
- **Once per release (D837):** a newer release is announced by a toast (sticky, with View update and ×) once. The
  version is kept in `updates.announcedVersion`. A manual check that finds a release counts as seeing it.
- **Skip this version (D841):** `updates.skippedVersion` hides the status segment, the toast and the Help entry for that
  version. A manual check still finds it and shows "Stop skipping". A newer release is announced again.
- A new channel (Settings › Updates › Channel) checks at once.
- A download that is running or finished stops further checks; it is applied first.

## Channels and the release list (D840, D865, DNEW-1, DNEW-2)

Releases come from the tag-triggered workflow (`docs/development-workflow.md#releases`). Each GitHub release carries the
Velopack feed of its channel: `releases.win.json` for a stable release (`v1.6.0`) and `releases.beta.json` for a
prerelease (`v1.7.0-beta.1`).

- **Stable** reads the feed of the channel `win`.
- **Beta** reads `beta` and `win` and offers the higher version, so a beta user also gets a stable release that passed
  the last beta. Stable releases keep one feed and need no change in the release script.
- Velopack never downgrades. Going from Beta back to Stable therefore waits until Stable passes the installed beta; the
  settings page says so ("ahead of the stable channel").

**Why `ChannelGithubSource`:** Velopack's `GithubSource` lists only the 10 newest releases (`per_page=10`), drops
prereleases afterwards, merges the feeds of all listed releases and takes the highest version. Ten betas or hotfixes in
a row would hide the newest stable release. `ChannelGithubSource` asks GitHub for the **100 newest releases** in one call
(shared by the Stable and Beta check of one run), keeps those that carry the channel's feed, and reads the feeds of the
10 newest of them. A hotfix of an older line published later (1.5.1 after 1.6.0) can't hide 1.6.0, because the highest
version wins, not the latest publication. The release date comes from the same list. Drafts aren't listed without a
token, so draft test releases (D866) never show up. Releases of the channel `test` (major version 0) aren't read.

The check is one request for the list plus up to 10 small feed downloads, against GitHub's anonymous limit of
60 requests per hour and IP address; one check a day is well inside it.

## Builds that can't update (DNEW-3)

`IAppUpdater.CanUpdate` is true only for the installed app (Setup.exe) and the portable zip, which Velopack
reports as installed (`UpdateManager.IsInstalled`). A `dotnet run` or Debug build can't: the update service never checks,
Settings › Updates shows the version and "Updates work only in the installed app.", and Help › Check for updates is
hidden (`AppCommand.ShownWhen`).

## Download and apply (D838, D839, D851)

- **Download:** "Download update" starts it in the background; closing the card doesn't stop it. The status bar segment
  and the card show the progress; × or Cancel stops it and deletes the partial file. Velopack checks the package's
  SHA-256 against the feed. A mismatch deletes the file and shows "The update didn't pass its check", a network or disk
  error shows its reason, and Retry downloads again.
- **Ready:** "Restart to update" in the segment, the Help entry and the card.
- **Restart now** counts the running work: pending job items (`IJobSystem.CountPendingAsync`), model downloads
  (`ModelDownloadActivity`) and a library maintenance task. With none, it quits at once. With some, the card asks:
  - **Wait for the jobs** (the segment says "Waiting for jobs"): every 5 s the count is taken; when it reaches zero a
    sticky countdown toast "Restarting to update in 60 s" (Restart now; × cancels) restarts at the end.
  - **Pause jobs and restart** quits the normal way (`IAppExit.ExitAsync`, which stops the jobs and queues their work
    again); they resume in the new version.
- **Apply after the exit:** `Program.Main` calls `UpdateExit.CompleteCleanExit`: `IRunMarker.MarkCleanExit()` first (so
  the restart doesn't offer a crash report, D851), then `UpdateService.ApplyAfterExit()` which starts Velopack's
  `Update.exe` (`WaitExitThenApplyUpdates`). The helper waits for the process to end, applies the package, and starts
  the new version only when the user chose Restart now. If the helper can't start, the exit still completes.
- **Any clean exit applies a pending update**, also a plain quit (silently, no restart), including a quit while jobs ran:
  the quit already stopped them, and they resume at the next start. Velopack also applies a pending package at the
  next start by itself. The exit is never delayed by the user's work.
- **Not while another copy runs (MFC-1249):** `Update.exe` ends every process that runs from the install folder, whatever
  its data folder. So `IRunningAppCopies` (Desktop: `WindowsRunningAppCopies`, by the program file's path) is asked at a
  start (`UpdateAtStart`), at an exit (`UpdateService.ApplyAfterExit`) and by Restart now, which shows a message instead.
  The update waits for the last copy to quit or a later start.
- **Failure at the next start (D841):** the version handed over is stored in `updates.applyingVersion`. If the app still
  runs an older one, a warning toast says the update wasn't applied.
- **"Updated to 1.7.0" (D842):** `updates.lastRunVersion` differs from the running version on the first start after an
  update (not after a fresh install): a toast with What's new, which shows the Markdown release notes stored in the
  running version's own package (`CurrentReleaseNotes`; the Markdown is the notes file the release script passes to `vpk pack
  --releaseNotes`, see `New-Installer.ps1`).

## Testing it

- **Unit tests:** `UpdateServiceTests` (UseCases), `UpdateRestartTests`, `UpdateViewModelTests`,
  `UpdateSegmentsAndSectionsTests`, `MarkdownDocumentTests` (Ui), `VelopackAppUpdaterTests` (feed choice and downloads
  against a fake GitHub, with Velopack's `TestVelopackLocator`) and `UpdateExitTests` (Desktop).
- **Real app, no network:** in a Debug build, `--simulate-update` replaces the updater with `SimulatedAppUpdater`, which
  offers a made-up release and "downloads" it in a few seconds. `tools/ui-smoke/auto-update.smoke` drives the card with it:

  ```powershell
  dotnet run --project src/MediaFileClassifier.Desktop -- --simulate-update --smoke tools/ui-smoke/auto-update.smoke --out artifacts/ui-smoke/update
  ```

## Unverified until the first real release

Everything below needs a published GitHub release and an installed older version, which doesn't exist before 1.6.0:

- that the release workflow's `releases.win.json` / `releases.beta.json` and package files have the names and the
  hashes `ChannelGithubSource` and Velopack expect (the tests use feeds written to the same format);
- delta updates (1.6.0 is the first release with Velopack packages, so the first update is a full one);
- `Update.exe` applying the package and restarting the app, and the "Applying update" window when the user waits;
- `CurrentReleaseNotes` from the installed package: Velopack keeps the full package of the installed version in the
  packages folder, and the notes inside come from the release script;
- the portable zip updating itself;
- the beta channel end to end (a `v1.7.0-beta.1` prerelease, then the stable release that follows it).

Check them with the first two real releases: install 1.6.0, publish 1.6.1 (and a `1.7.0-beta.1`), and watch the log
(`%LOCALAPPDATA%\MediaFileClassifier\logs`, lines "Checked for updates", "Applying update") and Velopack's own log next
to `Update.exe`.
