# Clean-machine check (MFC-859)

Checks that the published build runs where nothing of the developer setup exists: no .NET, no FFmpeg, no VLC, no Visual Studio. Windows Sandbox is not available on every machine (it needs Windows Pro or Enterprise), so there are two ways to run it.

## What the scripts check

| Script | What it does |
|---|---|
| `Get-NativeImports.ps1 <publish dir>` | Reads the import table of every native library and lists the DLLs it needs that the build doesn't carry. |
| `Test-PublishedBuild.ps1 <publish dir>` | Checks the expected files, runs the import check, starts the app with .NET and `PATH` stripped and an empty `--data-dir`, waits for the main window, checks the log (SkiaSharp and LibVLC available) and calls `LoadLibrary` on every native library. Exit code 1 on any failure. |

## On a real clean machine (a fresh Windows 11 VM)

1. Unzip `MediaFileClassifier-<version>-win-x64.zip` and copy this `tools/clean-machine` folder next to it.
2. Install PowerShell 7 (`winget install Microsoft.PowerShell`); the scripts don't run on Windows PowerShell 5.1. Then `pwsh -File Test-PublishedBuild.ps1 <unzipped folder>`. A missing Visual C++ Redistributable is reported for `onnxruntime.dll` without failing the check; install it before the model-analysis step.
3. Then the manual feature pass below.

## Windows Sandbox

When the feature is on (Windows Pro/Enterprise), `MediaFileClassifier.wsb` maps this folder and the unzipped build read-only and installs PowerShell 7 with winget and runs the script on start (needs network; if winget isn't there yet, install PowerShell 7 by hand and run the script). Edit the two host paths in it first.

## What a clean Windows 11 needs that the build does not carry

- **Visual C++ Redistributable 2015-2022 (x64).** `onnxruntime.dll` imports `vcruntime140`, `vcruntime140_1`, `msvcp140` and `msvcp140_1`. Without them, model analysis fails with a missing native library. Decision (user, 2026-12-11): not bundled; the installer (MFC-162) installs it, and the zip's release notes list it as a requirement. Microsoft download: <https://aka.ms/vs/17/release/vc_redist.x64.exe>.
- **FFmpeg** is not bundled (D068): videos get file-level metadata and no keyframe analysis until the user installs it (an `ffmpeg` folder next to the app, or `PATH`).

## Manual feature pass (on the VM, in this order)

1. Start the app: the window opens; Help > About shows the version.
2. Create a library and import a folder with a few photos and an MP4: thumbnails appear (SkiaSharp, SQLite).
3. Settings > Models: download a model, then analyse: tags/captions appear (ONNX Runtime, DirectML or CPU). The log line "Preferred execution provider" says which.
4. Open a video in the preview: it plays (LibVLC).
5. Search by a description and by a filter: results come back.
6. Close and start again: the library and settings are still there.
