# Installer test matrix (MFC-867, E19-S02-T03)

Installing, upgrading, reinstalling and uninstalling the Velopack installer (D830) on clean Windows 11 machines. Windows 10
is not supported (D039). Run it for every release that changes the installer, the pack id, the app data or the
prerequisites. The scripted part of the clean-machine check (`tools/clean-machine/README.md`) covers the native
libraries; this matrix covers the installer itself.

What the installer should do (D828, D831, D832):
- install per user, **without administrator rights**, into `%LOCALAPPDATA%\MediaFileClassifier.App`, add a Start menu
  shortcut (no desktop shortcut) and an entry in Settings > Apps > Installed apps, then start the app;
- install the Visual C++ 2015-2022 x64 runtime first when it's missing, which is the only step that asks for
  administrator approval (one UAC prompt);
- keep the app data (`%LOCALAPPDATA%\MediaFileClassifier`: settings, logs, caches, models) on upgrade, reinstall and
  uninstall; only Settings > General > App data > Remove app data removes the app's own files there (settings, logs, caches, models), and it keeps anything else in that folder;
- never touch libraries, which live wherever the user created them.

## Setup

- A Windows 11 VM (VMware here: Windows Sandbox needs Pro or Enterprise) with a snapshot **clean** taken right after
  Windows setup and updates, before anything else is installed. Each scenario says which snapshot it starts from.
- A second local account that is a **standard user** (not in Administrators), so the install is shown to need no
  administrator rights. Create it in Settings > Accounts > Other users.
- Copied into the VM, for example to `C:\mfc-test`:
  - `MediaFileClassifier-<version>-win-x64-Setup.exe` from `New-Release.ps1` (or its `-DryRun`);
  - `MediaFileClassifier-1.5.0-win-x64.zip` from the [v1.5.0 release](https://github.com/Raynir/media-file-classifier/releases/tag/v1.5.0) (scenario C);
  - `tools/clean-machine/Get-InstallState.ps1`, which prints what the installer left (read-only; runs on Windows
    PowerShell 5.1);
  - a few photos and a short MP4 in `C:\mfc-test\media`.
- Files copied into a VM carry no Mark of the Web, so SmartScreen stays quiet. To see what a downloaded, unsigned
  `Setup.exe` shows, mark it as downloaded once:
  `Set-Content C:\mfc-test\<setup>.exe -Stream Zone.Identifier -Value "[ZoneTransfer]`nZoneId=3"`.
- After each step that says **State**, run
  `powershell -ExecutionPolicy Bypass -File C:\mfc-test\Get-InstallState.ps1 -Library <library folder>`
  and keep the output. Run it in a normal (not elevated) PowerShell of the standard user. If you open an elevated shell
  with the administrator's credentials instead, the script still reads the standard user's folders and registry (the
  account signed in at the console; `-User <name>` picks another) and prints a warning that the shell runs as another
  account. Check the "Inspected account" line: the first VM run read the administrator's empty profile and reported
  an installed app as missing.

## Scenarios

| # | Scenario | Starts from | Account |
|---|---|---|---|
| A | Fresh install, VC++ runtime missing | clean snapshot | standard user |
| B | Fresh install, VC++ runtime present | A's end state, after uninstall (the runtime stays) | standard user |
| C | Upgrade a 1.5.0 zip user | clean snapshot | standard user |
| D | Reinstall over an existing install | B's end state | standard user |
| E | Uninstall, then reinstall: libraries open | D's end state | standard user |
| F | Remove app data, then uninstall | E's end state | standard user |

**A. Fresh install, VC++ runtime missing.** Sign in as the standard user. State (VC++ should be missing). Mark the
`Setup.exe` as downloaded and run it: SmartScreen shows "Windows protected your PC"; More info, Run anyway. Expected: a
UAC prompt for the VC++ runtime only (enter the administrator's credentials), then a progress window, then the app
starts. State: install folder present, Start menu shortcut, no desktop shortcut, HKCU uninstall entry, no HKLM entry,
VC++ installed. In the app: create a library in `C:\Users\<user>\Pictures\Test library`, import `C:\mfc-test\media`,
download the smallest model and analyse: tags appear (this needs the VC++ runtime). Close the app.

**B. Fresh install, VC++ runtime present.** Uninstall from Settings > Apps > Installed apps, then run `Setup.exe`
again. Expected: no UAC prompt at all, the app starts, the library from A is in the recent list and opens. State.

**C. Upgrade a 1.5.0 zip user.** From the clean snapshot, as the standard user: unzip the 1.5.0 zip to
`C:\Users\<user>\Apps\MFC-1.5.0`, start it, create a library, import the media, change a setting (for example the
theme), close it. State. Run the new `Setup.exe`. Expected: the installed app starts with the same setting and the
library in the recent list; it opens. The unzipped 1.5.0 folder is untouched (delete it by hand). State.

**D. Reinstall over an existing install.** With the app installed (and once more with it running), run the same
`Setup.exe` again. Expected: it installs again without errors (a running app is closed first) and starts; settings
and libraries are kept. State.

**E. Uninstall, then reinstall.** Uninstall from Settings > Apps > Installed apps. State: install folder, shortcut
and uninstall entry gone; app data and the library folder still there. Run `Setup.exe` again. Expected: the
library opens with all its items, thumbnails and tags, and the settings are as before. This is MFC-865's "done
when".

**F. Remove app data, then uninstall.** In the app: Settings > General > App data > Remove app data…, then Remove and
close. Before that, put a file of your own into `%LOCALAPPDATA%\MediaFileClassifier` (for example `keep.txt`). Expected:
the app closes, and after a few seconds `settings.json`, `logs`, `cache` and `models` are gone while `keep.txt` stays
(the folder itself goes only when nothing else is in it). State: the library folder is still there. Uninstall from Installed apps, reinstall: the app starts fresh (no recent
libraries, default settings); File > Open library opens the library with its items.

**G. Custom install folder (MFC-1159).** Download `MediaFileClassifier-<version>-win-x64-Setup-ChooseFolder.zip` as a standard user, mark it as downloaded, unzip it and run `MediaFileClassifier-ChooseInstallFolder.exe`. Expected: a small dialog with `%LOCALAPPDATA%\MediaFileClassifier.App` in the box. (1) Type `C:\Windows\App`, `C:\Program Files\App`, `C:\` and a folder that holds your own files: each is refused with a message. (2) Browse to `D:\Apps` (or another folder of your own): the box shows `D:\Apps\MediaFileClassifier`; Install starts Setup without a UAC prompt, the app starts and the install is in that folder. (3) Install an older version this way, then run the newer `Setup.exe` or the in-app update: the app updates in that folder and keeps its settings. (4) Uninstall from Installed apps: the folder is gone, the Start menu shortcut and entry are gone, app data and libraries stay. (5) Run the launcher again with the folder left over from step 4, and with the previous install still in place (an earlier install of this app is accepted and repaired).

Optional: `Setup.exe --installto C:\Users\<user>\Apps\MediaFileClassifier` installs into that folder (always a folder
of its own: uninstall deletes it), and the portable zip runs from any folder after unzipping.

## Results

Run on 2026-12-13 and 14 in a VMware VM: Windows 11 Pro build 26300, standard user `StandardUser`, VC++ 2015-2022
runtime 14.40 already in the image. The installer was `MediaFileClassifier-1.6.0-vmtest.2-win-x64-Setup.exe` (commit
`cbe6a2e0`), except where the note says otherwise.

| # | Date | Result | Notes |
|---|---|---|---|
| A | 12-13 | Partial | SmartScreen appeared (expected: the installer is unsigned; signing is research only in 1.6.0). No VC++ prompt: the image already has the runtime, so the "runtime missing" path (one UAC prompt) was **not exercised**. The app started; a library was created and analysed, tags appeared. Videos failed: FFmpeg wasn't put next to the executable (it is no longer bundled, D827). |
| B | 12-14 | Pass | Reinstall after uninstall took longer than expected but needed no prompt; the app started and the library was in the recent list and opened. |
| C | 12-14 | Pass, with issues | The 1.5.0 zip's first start was slow, and the UI froze at times during analysis (MFC-1163). Creating a library showed no progress (MFC-1161). The new `Setup.exe` then installed and kept all settings and libraries. |
| D | 12-14 | Pass | Running `Setup.exe` with the app open closed the running instance (repair), installed again and started; settings were kept. |
| E | 12-14 | Pass | After uninstall and `Setup.exe`, the installer simply installed (no repair prompt); settings and library were kept. Opening a library showed no busy indication (MFC-1161). |
| F | 12-14 | **Fail, build predates the fix** | `keep.txt` and the whole folder were deleted. See below. After the reinstall the settings were default, there were no recent libraries, and File > Open library opened the library with its items (pass). |
| F, G | 12-17 | Pass | Retest with `1.6.0-vmtest.3` and `.4` (develop `e99a0d10`, auto-update merged): Remove app data kept the user's own file; the launcher refused the protected folders, installed into a chosen folder, updated there from vmtest.3 to vmtest.4 with `Setup.exe` keeping the settings, and uninstalled cleanly. The in-app update is first checked against the real 1.6.0 release. |
| `--installto` | 12-14 | Pass | `Setup.exe --installto C:\Program Files\MFC` ran the app from `C:\Program Files\MFC\current\`. |

**Scenario F.** Commit `5ddea536` (the first Remove app data) deleted the whole data folder; `cbe6a2e0` (vmtest.2)
changed it to delete only the app's own entries (`AppDataEntries`) and the folder when it is empty. The only log the
VM kept from C to F, `CDEF/mfc-20261214.log`, is a start of **`1.6.0-vmtest.1 (5ddea53)`** at
`C:\Program Files\MFC\current\`, so a vmtest.1 setup was in use in that part of the run, and its behaviour matches
what was seen. Velopack's uninstall only deletes the install folder (`MediaFileClassifier.App`), not the data folder.
The current code keeps `keep.txt`: `Helper_DeletesOnlyTheAppsOwnEntries_AndKeepsWhatTheUserPutThere` runs the real
helper. F needs a **retest with the current build** (not done yet); the other scenarios are unaffected.

Other observations: the log of the 1.5.0 zip run (`AB/mfc-20261214.log`) shows two warnings of the 1.5.0 code that are
not installer issues, "A library write can't wait for another write of the same library (D072)" (MFC-1155) and
"Couldn't delete a thumbnail" (MFC-1156), both in 1.6.0. The logs of the installed builds in A, B and D were not kept.

<details>
<summary>Get-InstallState output of the run</summary>

Every block of the run reported the install folder, Start menu shortcut, uninstall entry and app data as **missing**,
even while the app ran. The script was run in an elevated shell of another administrator account (`CleanStateTest\CS`)
and read that account's profile instead of `StandardUser`'s, so these outputs prove nothing about the install; the
install itself was checked by hand (the app ran, Installed apps listed it). The script now reads the console user's
profile and warns about the mismatch. The lines that don't depend on the profile were the same in all blocks:
Windows 11 Pro 26300, VC++ 14.40.33816.00 installed.

</details>
