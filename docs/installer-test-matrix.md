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
  and keep the output.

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

Optional: `Setup.exe --installto C:\Users\<user>\Apps\MediaFileClassifier` installs into that folder (always a folder
of its own: uninstall deletes it), and the portable zip runs from any folder after unzipping.

## Results

Not run yet.
