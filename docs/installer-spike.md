# Installer and update technology spike (MFC-169)

Spike E19-SP01, done 2026-12-11. It answers this question: which technology builds the Windows installer and delivers
updates? It unblocks E19-S02 (installer) and E19-S05 (auto-update).

**Decision (confirmed by the user):** Velopack. The pack id is `MediaFileClassifier.App`. Uninstalling always keeps
the app data, and removing it becomes an in-app action. See "Decisions" below.

## Candidates checked (2026-12-11)

| Criterion | Velopack 1.2.161 | MSIX | Inno Setup 7.1.1 | WiX 6/7 (MSI) |
|---|---|---|---|---|
| Per-user install, no admin | Yes, verified: `Setup.exe` is `asInvoker` and writes its uninstall entry under HKCU | Yes | Yes (`PrivilegesRequired=lowest`) | Possible, but per-user MSIs are awkward |
| Delta updates | Built in (zstd). Measured 1.8 MB from 1.4.1 to 1.5.0 | Block-map differential download | No: each update is a full ~100 MB installer | No |
| Update framework | SDK `UpdateManager`, with GitHub Releases as the feed (`GithubSource`) | App Installer file | None: S05 would build check, download and apply | None |
| Large native dependencies (ONNX Runtime, FFmpeg, LibVLC) | Unchanged files cost nothing in a delta (367 of 384 files unchanged in the measurement) | Fine | Every update ships them again | Every update ships them again |
| Unsigned build (1.6.0 ships unsigned) | SmartScreen: "Windows protected your PC", then More info, then Run anyway | **Won't install** without Developer Mode or a trusted certificate | SmartScreen, as for Velopack | SmartScreen |
| Signing later | `vpk pack --signParams` (signtool), `--azureTrustedSignFile` (Azure Artifact Signing), `--signTemplate` | Required | signtool | signtool |
| Uninstall keeps `%LOCALAPPDATA%\MediaFileClassifier` | Yes, verified, as long as the pack id differs from that name | No: a packaged app's AppData writes are redirected and deleted on uninstall | Yes | Yes |
| Stable and Beta channels | `vpk pack --channel`, and `UpdateOptions.ExplicitChannel` at run time | Separate packages | Build it ourselves | Build it ourselves |
| GitHub Actions on `windows-latest` | `dotnet tool install -g vpk`. `vpk download github` fetches the previous release so a delta can be made; `vpk upload github` publishes | Works | Works | Works |
| License | MIT | Free | Free. Commercial users are asked, not required, to buy a licence | Open Source Maintenance Fee for revenue-generating use (exempt under US$10k a year) |
| Effort and maintenance | Low. Risk: a small project (Velopack Ltd), the successor to Squirrel.Windows | Medium, plus sandbox quirks | Low for the installer, high for the updater | High |

Sources: [Velopack docs](https://docs.velopack.io/) (installer, uninstalling, hooks, channels, deltas, signing,
update sources), [Velopack releases](https://github.com/velopack/velopack/releases),
[MSIX signing overview](https://learn.microsoft.com/en-us/windows/msix/package/signing-package-overview),
[Inno Setup downloads](https://jrsoftware.org/isdl.php), [WiX release notes](https://docs.firegiant.com/wix/whatsnew/releasenotes/).

## Prototype measurements

The prototype builds the real v1.4.1 and v1.5.0 tags with the same `dotnet publish` arguments as
`tools/publish-release/New-Release.ps1` (self-contained win-x64, Release), packs them with Velopack 1.2.161, and
installs, starts, updates and uninstalls them on the developer machine (Windows 11 Home), without elevation.

| What | Value |
|---|---|
| Publish folder | 226 MB, 380 files |
| `Setup.exe` (installer, includes the full package) | 103.0 MB |
| Full package (`.nupkg`, zip) | 95.8 MB |
| **Delta package 1.4.1 → 1.5.0** | **1.8 MB** (17 files patched, 367 unchanged) |
| Portable zip (made by the same `vpk pack`) | 95.8 MB |
| Install (`Setup.exe --silent`) | 2.1 s |
| Rebuild the full package from the delta (`Update.exe patch`) | 7.4 s |
| Apply the update (`Update.exe apply`) | 3.2 s |
| Uninstall | 4.2 s |
| Disk use after install | 327 MB: the app plus the latest full package, which Velopack keeps as the base for the next delta |
| `vpk pack` per version | about 30 s |

All 18 checks of `Test-VelopackSpike.ps1` passed:
- the install ran without elevation, put the app under `%LOCALAPPDATA%`, and added a Start menu shortcut and an HKCU uninstall entry;
- 1.4.1 started and opened its main window;
- the delta rebuilt 1.5.0, the update applied, and 1.5.0 started;
- uninstall removed the install folder, the shortcut and the uninstall entry;
- the app-data folder kept all 20 files outside `logs\`.

These builds have no ReadyToRun. 1.6.0 turns it on (MFC-857), and `docs/release-sizes.md` puts its zip at 124 MB
instead of 93 MB, so expect `Setup.exe` and the full package to be about 30 MB bigger. A delta between two
ReadyToRun builds still carries only the assemblies that changed, but a precompiled assembly differs more between
builds than an IL-only one. The 1.6.0 numbers weren't measured, because the `win-x64` publish profile isn't on
develop yet (see the PR).

A delta grows with what changed. A release that bumps ONNX Runtime, FFmpeg or LibVLC re-ships those files, still
compressed. A client more than 10 deltas behind, or one for which the deltas add up to more than the full package,
downloads the full package instead.

### Not verified

- **Clean machine.** Windows Sandbox isn't available on Windows 11 Home. E19-S02-T03 needs a clean Windows 11 VM.
- **SmartScreen on a downloaded `Setup.exe`.** Files built locally carry no Mark of the Web, so the warning never
  showed. The warning above is the documented behaviour for unsigned downloads.
- **The interactive `Setup.exe`.** The test installs with `--silent`, which doesn't start the app afterwards. A normal
  install shows a progress window and then starts the app.
- **The in-app update flow** (`UpdateManager.CheckForUpdatesAsync`, `DownloadUpdatesAsync`, `ApplyUpdatesAndRestart`).
  The test calls `Update.exe patch` and `Update.exe apply` directly, which is what the SDK does under the hood.
- **Building on GitHub Actions.** It wasn't run. `vpk` is a .NET tool, so it should install on `windows-latest`.

## Findings that shape S02 and S05

1. **The pack id must not be `MediaFileClassifier`.** Velopack installs into `%LOCALAPPDATA%\<packId>` (`current\`,
   `packages\`, `Update.exe`) and deletes that whole folder on uninstall. The app data (settings, logs, downloaded
   models) lives in `%LOCALAPPDATA%\MediaFileClassifier`. With the same name, uninstalling would delete it.
2. **`VelopackApp.Build().Run()` must be the first line of `Main`.** Velopack starts the app with hook arguments
   (`--veloapp-install`, `--veloapp-uninstall`, ...) during install, update and uninstall. Without the call, the app
   opens its main window for each hook and Velopack kills it after 60 s. This happened in the first prototype run.
   `vpk pack` checks that the call is there (`--skipVeloAppCheck` skips the check). The call goes before the
   `--data-dir` parsing, logging and the host.
3. **The uninstaller has no UI.** Uninstall hooks can't show a window, have 30 s and can't cancel. S02's "remove app
   data if ticked" can't be an uninstaller checkbox, so it becomes an in-app action (user decision, DNEW-3).
4. **There's no folder picker.** `Setup.exe` installs straight into `%LOCALAPPDATA%\MediaFileClassifier.App` and
   starts the app. A custom location is possible with `Setup.exe --installto <dir>`, or with an MSI from
   `vpk pack --msi` (Velopack's own WiX fork, so no maintenance fee), if it's ever needed.
5. **`Update.exe` is a GUI-subsystem program.** Scripts must wait for it (`Start-Process -Wait`). Uninstall finishes
   from a detached `cmd.exe` that removes the folder after about 3 s.
   In one run, `Setup.exe --silent -- --data-dir <dir>` (arguments for the app after `--`) hung without logging
   anything, so the test doesn't pass app arguments to Setup.
6. **Each GitHub release holds one full package and one delta.** CI must `vpk download github` the previous release
   before `vpk pack`, so the delta is made against it. A Beta channel needs its own `--channel beta` feed file
   (`releases.beta.json`) and prerelease GitHub releases (`GithubSource(..., prerelease: true)`).

## How to run the prototype

Needs the .NET SDK, the `vpk` tool and about 1 GB of free disk space.

```powershell
dotnet tool install -g vpk
pwsh tools/installer-spike/New-VelopackSpike.ps1     # builds v1.4.1 and v1.5.0 into artifacts/installer-spike
pwsh tools/installer-spike/Test-VelopackSpike.ps1    # install, start, delta update, uninstall; exit code = failed checks
```

- `New-VelopackSpike.ps1` checks each ref out into a temporary git worktree, adds the Velopack package and
  `VelopackApp.Build().Run()` there only, publishes, and packs. `-Refs` and `-Versions` pick other builds, for example
  `-Refs v1.5.0, HEAD -Versions 1.5.0, 1.6.0-spike.1`.
- `Test-VelopackSpike.ps1` installs under the pack id `MediaFileClassifier.Spike`, so a real install can coexist. It
  starts the app with `--data-dir` on a temporary folder, so the real app data isn't touched. It stops if a spike
  install already exists.
- Velopack's own log is `%LOCALAPPDATA%\velopack\velopack_MediaFileClassifier.Spike.log`.

## What S02 and S05 need to do

**E19-S02 (installer)**
- Add the `Velopack` package to `MediaFileClassifier.Desktop`, and put `VelopackApp.Build().Run()` first in `Main`.
- Publish with the `win-x64` publish profile (MFC-857), then pack with `vpk pack --packId MediaFileClassifier.App --packTitle "Media File Classifier" --mainExe
  MediaFileClassifier.Desktop.exe --runtime win-x64 --icon <ico>`, with `--shortcuts StartMenuRoot` (plus `Desktop`
  if the optional desktop shortcut stays) and `LICENSE`, `THIRD_PARTY_NOTICES.md` and `licenses\` in the pack folder.
- Add the in-app "Remove app data" action: it deletes settings, logs, caches and models (never libraries) and then
  points to Windows' uninstall. Reword the S02 criterion to match.
- Run the clean-VM matrix (T03): install, upgrade over an older version, uninstall, then reinstall and reopen a library.

**E19-S06 (release pipeline)**
- In the tag-triggered workflow on `windows-latest`: publish, `vpk download github --repoUrl ... --channel <c>`, then
  `vpk pack`, then `vpk upload github --publish --releaseName ... --tag v<version>` (with `--pre` for Beta). Keep the
  portable zip as a release asset in place of today's hand-made zip.

**E19-S05 (auto-update)**
- `UpdateManager` with `GithubSource("https://github.com/Raynir/media-file-classifier", null, prerelease: beta)`.
  Check at startup and once a day, with an opt-out setting.
- Show the release notes from the release (`UpdateInfo.TargetFullRelease.NotesMarkdown`), download in the
  background, and call `ApplyUpdatesAndRestart` (or `WaitExitThenApplyUpdates`) only when no jobs are running, or
  after the user confirms.
- Beta: `UpdateOptions.ExplicitChannel = "beta"`. Switching back to Stable needs `AllowVersionDowngrade = true` and
  an explicit apply.
- Unauthenticated GitHub API calls are limited to 60 an hour per IP, which a daily check stays well under.

**E19-S04 (signing, research only in 1.6.0):** `vpk pack` signs every binary and `Setup.exe` once given
`--signParams` or `--azureTrustedSignFile`, so signing later is a pipeline change only.
