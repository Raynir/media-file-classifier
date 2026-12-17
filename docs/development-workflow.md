# Development workflow

The branching and commit rules (D064).

## Branches

| Branch | Purpose |
|--------|---------|
| `main` | The latest finished milestone. Changes only through release and hotfix merges. |
| `develop` | Integration branch. Feature branches start here and merge back here. |
| `feature/MFC-<key>-<short-description>` | One sub-task, e.g. `feature/MFC-222-solution-layout`. A Story whose sub-tasks are tightly coupled can use one branch for the whole Story, e.g. `feature/MFC-51-solution-structure`. |
| `release/<version>` | Staging for a release, where the final tests run. |
| `hotfix/<version>` | An urgent fix to `main`, e.g. `hotfix/1.0.1`. |

## Releases

- **MVP milestones:** at the end of each milestone, cut `release/M0` … `release/M5` from `develop`, test it, update `CHANGELOG.md`, merge it into `main` and back into `develop`, and tag `main` as `m0` … `m5`. Those tags stay as they are.
- **From 1.0.0:** `release/1.0.0`, `release/1.1.0` and so on, tagged `v1.0.0`, `v1.1.0` (SemVer, D058). A hotfix (`hotfix/1.0.1`) branches from `main`, merges into `main` and `develop`, and is tagged `v1.0.1`.
- **The version comes from the tag, checked against `Directory.Build.props`.** `<Version>` in `Directory.Build.props` is bumped by hand on the release branch, so local and test builds show it. The release workflow builds with the tag's version, and refuses a tag whose version without its suffix (`1.6.0` for `v1.6.0-beta.1`) differs from `<Version>`. The SDK appends the commit SHA, so the app shows `1.6.0 (3bace9e)` in Help › About and in the first log line; the release checks the published app's version is exactly `<tag version>+<commit>`.
- **The installed app updates itself from these releases:** how it finds, downloads and applies them, and what a release must contain for that, is in [Auto-update](auto-update.md).
- **Releases are built by GitHub Actions** (`.github/workflows/release.yml`, MFC-166) when a `v*` tag is pushed. That is the canonical path. `tools/publish-release/New-Release.ps1`, which the workflow runs, also works locally to build test packages (`-DryRun`, below), and only as a fallback for a real release.

### Steps

1. Branch `release/<version>` from `develop` (a hotfix from `main`).
2. On the branch: set `<Version>` in `Directory.Build.props`, and move the changelog entries to the version: rename `## Unreleased` in `CHANGELOG.md` to `## <version> — <yyyy-mm-dd>` and add a new empty `## Unreleased` above it. Then write the user-facing notes: add a `## <version> — <yyyy-mm-dd>` section to `RELEASE-NOTES.md` under its empty `## Unreleased` (short, for regular users, grouped under New, Improved and Fixed, one or two plain sentences per item, no Jira keys, epic or story ids, decision numbers, class names or developer-only changes). The release notes are that section, word for word, plus a Requirements and a Download size section the script adds, with no link to the changelog; the release fails if the section is missing or empty (a test tag with an empty Unreleased gets "Test build."). Run the final tests, and check Help › About shows the version.
3. Open a PR into `main` and merge it.
4. Tag the merge commit with an annotated tag, and push it:

   ```powershell
   git checkout main; git pull
   git tag -a v1.6.0 -m "Media File Classifier 1.6.0"
   git push origin v1.6.0
   ```

5. The push starts the **Release** workflow (Actions tab, about 20 minutes). It runs `ci.yml`'s build and tests, then on `windows-latest` installs `vpk` at the version of the `Velopack` package in `Directory.Packages.props` and runs `New-Release.ps1 -Tag v1.6.0`, which:
   - checks the tag (SemVer, matches `Directory.Build.props`, HEAD is the tag, no release with that tag exists yet, draft or not: it never overwrites one);
   - takes the notes from the `## 1.6.0` section of `RELEASE-NOTES.md` (`CHANGELOG.md` is not used); they also go into the Velopack package, so the app's update prompt shows them;
   - publishes with the `win-x64` publish profile (`src/MediaFileClassifier.Desktop/Properties/PublishProfiles/win-x64.pubxml`: self-contained, ReadyToRun, no trimming; about 305 MB unpacked) and `-p:Version=<tag version>`, and packs it with Velopack (`tools/publish-release/New-Installer.ps1`, D830). It first fetches the channel's latest release from GitHub (`vpk download github`) so a delta update can be made. Releases before 1.6.0 have no Velopack packages, and a hotfix of an older line (1.5.1 after 1.6.0) gets no delta, only the full package;
   - creates the GitHub Release `v<version>` as a draft with these files, and publishes it once all are uploaded:
     - `MediaFileClassifier-<version>-win-x64-Setup.exe` (about 134 MB): the per-user installer. No administrator rights; it installs into `%LOCALAPPDATA%\MediaFileClassifier.App` (D831), adds a Start menu shortcut and starts the app. When the Visual C++ runtime is missing (D828) it installs that first, with one UAC prompt. `Setup.exe --installto <folder>\MediaFileClassifier` installs elsewhere (always its own subfolder: uninstall deletes the install folder);
     - `MediaFileClassifier-<version>-win-x64-Setup-ChooseFolder.zip` (about 135 MB, MFC-1159): `Setup.exe` with `MediaFileClassifier-ChooseInstallFolder.exe` (built from `tools/MediaFileClassifier.InstallLauncher`, .NET Framework 4.8, about 20 KB) and a README. The launcher shows a folder box with Browse, refuses protected folders (Windows, Program Files, ProgramData, drive roots, network paths), folders it can't write to without admin rights and folders that already hold other files (uninstall deletes the whole install folder), and runs the `Setup.exe` beside it with `--installto <folder>`; Browse always adds a `MediaFileClassifier` subfolder. `--folder <path>` skips the dialog and other arguments (`--silent`) go on to Setup. Velopack 1.2.161 and the 1.3.39 prerelease have no folder page of their own. Update and uninstall run from the chosen folder (`Update.exe` sits in its root) and Settings > Apps lists the install once;
     - `MediaFileClassifier-<version>-win-x64.zip` (about 127 MB): the portable zip, which runs from any folder (the app is under `current\`);
     - a `.sha256` file for both;
     - the update feed the app reads (E19-S05): `*-<version>-full.nupkg`, `*-<version>-delta.nupkg`, `releases.win.json`, `assets.win.json` and `RELEASES` (for the `beta` channel `*-<version>-beta-full.nupkg`, `releases.beta.json`, `RELEASES-beta` and so on).

   A version with a suffix (`v1.6.0-beta.1`) becomes a GitHub prerelease in the Velopack channel `beta`, with the notes of a `## 1.6.0-beta.1` section if there is one, else of `## Unreleased` (`<Version>` must still be `1.6.0`); a plain version goes to the stable channel `win` and becomes "Latest", unless a newer stable release exists (a hotfix of an older line). The job summary shows the size (installer, zip, unpacked and a breakdown by native library, also in the release notes) and the row for `docs/release-sizes.md`. If the job fails after the draft was created, delete the draft on GitHub (`gh release delete v<version> --yes`) and re-run the workflow.
6. Add the release's row to `docs/release-sizes.md` (from the job summary; the log warns when the zip grew more than 10%).
7. Merge `main` back into `develop`.

An FFmpeg copied into the install folder is lost on every update, because Velopack replaces that folder: the app also looks in the `ffmpeg` folder of the app data folder (`%LOCALAPPDATA%\MediaFileClassifier\ffmpeg`), which updates leave alone (D881, D882).

### Trying the workflow

Push a test tag with major version 0 (for example `v0.0.1-ci-test.1`; Velopack refuses versions below 0.0.1) from any branch that has the workflow. Everything runs as for a real release, with the `## Unreleased` notes and without the `Directory.Build.props` check, but in the Velopack channel `test`, and the release stays a draft. Check its assets, then delete both: `gh release delete v0.0.1-ci-test.1 --cleanup-tag --yes`.

### Local packages (clean-VM tests)

`New-Release.ps1` runs on your machine with the .NET SDK, PowerShell 7, an authenticated `gh` and the Velopack CLI at the version of the `Velopack` package (`dotnet tool install -g vpk --version 1.2.161`; the script stops on a mismatch). From the repository root:

```powershell
pwsh tools/publish-release/New-Release.ps1 -DryRun -Version 0.0.1-vm.1
```

builds and packs into `artifacts/release/<version>/` (Setup.exe, zip, `.sha256`, `installer/` with the feed, `publish/`, `notes.md`, `size-report.md`) and prints the `gh` commands instead of running them. Without `-Version` it uses `<Version>` of `Directory.Build.props`; `-Section Unreleased` takes those notes; `-SkipBuild` reuses the packages of an earlier run. `-Draft` creates a draft release from the current (pushed) commit instead. `pwsh tools/clean-machine/Test-PublishedBuild.ps1 artifacts/release/<version>/publish` checks the build's native libraries; `tools/clean-machine/README.md` has the manual pass for a clean VM, installer included. A real release from your machine (`New-Release.ps1 -Tag v<version>` on the checked-out, pushed tag) is only a fallback for when Actions is down.

## Commits

- Keep each commit atomic: one logical change that builds on its own.
- End the message with the Jira key of the sub-task it implements:

  ```text
  Add shared build configuration MFC-224
  ```

- The key links the commit to the issue's Development panel in Jira.

## Pull requests

- Open pull requests from `feature/*` into `develop`.
- The title names the Story or sub-task key.
- The **CI** checks must pass: *Build and test (Windows)*, *Build shared projects (Linux)* and *Build Android head*.
- A UI change runs the real-app check and attaches its key screenshots:

  ```powershell
  dotnet run --project src/MediaFileClassifier.Desktop -- --smoke tools/ui-smoke/sample.smoke --out artifacts/ui-smoke
  ```

  Exit code 0 means every step passed and no error or Avalonia warning was logged. Steps, options and output are in [testing.md](testing.md#real-app-checks-ui-smoke-tool).

## Opt-in tests

A plain `dotnet test` (and CI) skips tests that are slow, heavy or need the network or large files. Each one is switched on by an environment variable and skips with a message that names it.

| Variable | Test | Needs | Cost |
|---|---|---|---|
| `MFC_QUALITY_TESTS=1` | `Siglip2QualityTests` (SigLIP 2 embedding quality against the D094 baselines) | `models/siglip2` or `MFC_SIGLIP2_DIR`, and the fetched `eval/corpus` | About 2 minutes, all CPU cores, so it makes timing tests fail if it runs alongside them |
| `MFC_NETWORK_TESTS=1` | `ModelCatalogTests` network checks | Network access | A few requests |
| `MFC_PERF_TESTS=1` | The performance bounds of timing tests (`TestPerformance`, MFC-1025): write latency, list scrolling, statistics, metadata reads, search and decode speed | An otherwise idle machine | The tests run anyway; only the bounds are added |
| `MFC_LARGE_TESTS=1` | The tests marked `[Large]` (trait `Size=Large`; 100k-item libraries, VACUUM of large databases, one library per schema version, benchmarks), see [Large tests](testing.md#large-tests) | Time and an otherwise idle machine | About 5 minutes more in `Infrastructure.Tests` |

Run one on its own, never with the whole suite:

```powershell
$env:MFC_QUALITY_TESTS = "1"
dotnet test --project tests/MediaFileClassifier.Evaluation.Tests -- --filter-class "*Siglip2QualityTests"
```

The performance bounds run one test project at a time, with nothing else busy on the machine:

```powershell
$env:MFC_PERF_TESTS = "1"
dotnet test --project tests/MediaFileClassifier.Infrastructure.Tests
dotnet test --project tests/MediaFileClassifier.Ui.Tests -- --filter-class "*ListViewTests"
```

## Android development

The Android app is `src/MediaFileClassifier.App.Android` (E20). It needs the .NET **android workload**, the **Android SDK** and a **JDK**, and none of these are needed for the desktop app. The solution marks the head `Build Project="false"` (D080), so `dotnet build` and `dotnet test` at the repository root skip it, and work without any of this. CI builds the head in its own job, *Build Android head*.

All commands below are PowerShell, run from the repository root. Don't run them from Git Bash: it rewrites device paths such as `/sdcard/...` into Windows paths.

### Install the toolchain

Choose one route.

**Visual Studio route.**

1. In the Visual Studio Installer, add the **.NET Multi-platform App UI development** workload.
2. That installs the android workload, the Android SDK (`C:\Program Files (x86)\Android\android-sdk`) and Microsoft OpenJDK (`C:\Program Files\Android\openjdk\jdk-21.*`), and registers both locations for `dotnet build`.

**Command-line route.**

1. From an **elevated** terminal, install the workload:

   ```powershell
   dotnet workload install android
   ```

2. Install the SDK and the JDK that the project needs, to folders without spaces:

   ```powershell
   dotnet build src/MediaFileClassifier.App.Android -t:InstallAndroidDependencies -p:AndroidSdkDirectory=C:\android-sdk -p:JavaSdkDirectory=C:\jdk -p:AcceptAndroidSdkLicenses=True
   ```

3. Tell later builds where they are. You can pass the same `-p:AndroidSdkDirectory=...` and `-p:JavaSdkDirectory=...` to every build, or set the variables once:

   ```powershell
   [Environment]::SetEnvironmentVariable("ANDROID_HOME", "C:\android-sdk", "User")
   [Environment]::SetEnvironmentVariable("JAVA_HOME", "C:\jdk", "User")
   ```

   Open a new terminal afterwards. If Visual Studio's Android tools are also installed, the JDK they registered wins over `JAVA_HOME` (`ANDROID_HOME` still works), so pass `-p:JavaSdkDirectory=...` to use another JDK.

To check either route:

```powershell
dotnet workload list
dotnet build src/MediaFileClassifier.App.Android
```

The first command should list `android`. The second should end with `Build succeeded.` and 0 warnings.

`adb` is in the SDK's `platform-tools` folder. The commands below keep its path in a variable. Change it if your SDK is elsewhere:

```powershell
$adb = "C:\Program Files (x86)\Android\android-sdk\platform-tools\adb.exe"
```

### Prepare a phone

1. **Turn on developer options.** On the phone, open **Settings › About phone › Software information** and tap **Build number** seven times. On other brands than Samsung, it's **Settings › About phone**.
2. **Turn on USB debugging** in **Settings › Developer options**.
3. **Connect the phone over USB**, and accept the **Allow USB debugging?** prompt for this computer.
4. **Check the connection:**

   ```powershell
   & $adb devices
   ```

   The phone should be listed as `device`. `unauthorized` means the prompt wasn't accepted.

The head targets arm64 phones on Android 8.0 (API 26) or later.

### Build, deploy and run

**Debug.** This builds, installs and starts the app in one step, taking about a minute and a half:

```powershell
dotnet build src/MediaFileClassifier.App.Android -t:Run
```

**Release.** This is AOT-compiled with LLVM (D081), takes about 4 minutes, and is the build to measure with:

```powershell
dotnet publish src/MediaFileClassifier.App.Android -c Release -o artifacts\android
& $adb install -r artifacts\android\com.raynir.mediafileclassifier-Signed.apk
& $adb shell monkey -p com.raynir.mediafileclassifier -c android.intent.category.LAUNCHER 1
```

The last command starts the app. `artifacts/` is git-ignored.

Both builds are signed with this machine's debug key; release signing comes with E20-S09. If you have more than one device connected, pick one with `-p:AdbTarget="-s <serial>"` on `dotnet build`, and with `-s <serial>` on `adb`.

To remove the app and its data:

```powershell
& $adb uninstall com.raynir.mediafileclassifier
```

### Read logs

The head doesn't write log files yet (MFC-979). For now, use logcat:

```powershell
& $adb logcat -s MfcSpike                      # the smoke-test page's results
& $adb logcat AndroidRuntime:E DOTNET:E *:S    # crashes and .NET runtime errors
& $adb logcat -b crash                         # the crash buffer
```

Press Ctrl+C to stop. Add `-d` to print what's there and exit, and run `& $adb logcat -c` first to clear old lines.

### The smoke-test page

The head opens on the MFC-18 smoke-test page: buttons for SQLite, folder access (SAF), vector search and ONNX Runtime. Its results go to the page and to the `MfcSpike` logcat tag. You can also start a script of checks from the command line:

```powershell
$activity = & $adb shell cmd package resolve-activity --brief com.raynir.mediafileclassifier | Select-Object -Last 1
& $adb shell am start -n $activity --es spike "'sqlite;vectors:100000'"
```

Keep the single quotes inside the double quotes: `adb shell` hands the line to the phone's shell, which would otherwise split it at the `;`.

The checks are `sqlite`, `saf`, `vectors:<count>` and `onnx:<model>:<provider>`. The model is `e5` or `siglip2`, and the provider is `cpu`, `xnnpack` or `nnapi`.

The ONNX checks need the model files on the phone. See [the smoke test findings](spikes/android-smoke-test.md) for the files. Copy them as follows:

1. Start the app once, so that Android creates its folder.
2. Push the files:

   ```powershell
   $models = "/sdcard/Android/data/com.raynir.mediafileclassifier/files/models"
   & $adb shell mkdir -p "$models/e5" "$models/siglip2"
   & $adb push model_int8.onnx sentencepiece.bpe.model "$models/e5/"
   & $adb push text_model_int8.onnx tokenizer.model "$models/siglip2/"
   & $adb shell chmod -R a+rwX $models
   ```

The `chmod` is needed because folders that `adb` creates belong to the shell user. Without it, the app can't open them, and ONNX Runtime fails with `system error number 13`.

### Troubleshooting

- **`NETSDK1147: To build this project, the following workloads must be installed: wasm-tools`**, even for a plain `dotnet new android` project.
  - **Cause:** an SDK update installed workload manifests whose packs are missing. In MFC-18, the mono toolchain needed `Microsoft.NET.Runtime.MonoTargets.Sdk` 10.0.14 and only older versions were installed.
  - **Fix:** run `dotnet workload update` from an **elevated** terminal, then `dotnet workload install android`. Wait for the installer to finish before retrying. With the Visual Studio route, updating Visual Studio in its installer does the same.
- **`INSTALL_FAILED_UPDATE_INCOMPATIBLE`:** the installed app was signed with another machine's debug key. Uninstall it first.
- **`adb: no devices/emulators found`, or the device shows as `unauthorized`:** reconnect the cable, and accept the USB debugging prompt on the phone.
- **`Shell does not have permission to access user 150`** (or another number) after some `adb shell` commands: Samsung's Secure Folder is a second user. The message is harmless.
