<#
.SYNOPSIS
    Checks a published build for the things a machine without a developer setup would miss (MFC-859).

.DESCRIPTION
    1. Every native file the app loads is in the folder (the list below, one entry per dependency of
       docs/native-dependencies.md), and the build carries the .NET runtime (hostfxr, coreclr).
    2. Imports of the native libraries (Get-NativeImports.ps1): only the Visual C++ runtime is expected to be missing.
    3. Starts the app the way a clean machine would see it: no .NET on PATH or in DOTNET_ROOT, PATH cut down to the
       Windows folders (so no FFmpeg, no VLC, no .NET), and an empty app-data folder (--data-dir). It waits
       for the main window, then reads the log and checks what each native dependency reported.
    4. Loads every native library of the build with LoadLibrary, the way the app's P/Invokes do, and reports failures
       with the Windows error code (126 = a dependency is missing; for onnxruntime.dll that is the known Visual C++ Redistributable prerequisite and is reported without failing).
    On a developer machine this is a simulation: System32 still holds the Visual C++ runtime and DirectML. The real
    thing is a clean Windows VM, see tools/clean-machine/README.md. Exit code 1 when anything failed. Needs PowerShell 7 (pwsh).

.PARAMETER PublishDir
    The published app folder (the unzipped release).

.PARAMETER WaitSeconds
    How long to let the app run before reading the log. Default 20.

.EXAMPLE
    pwsh tools/clean-machine/Test-PublishedBuild.ps1 artifacts/release/1.6.0/publish
#>
#requires -Version 7
[CmdletBinding()]
param([Parameter(Mandatory)][string] $PublishDir, [int] $WaitSeconds = 20)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path $PublishDir).Path
$failures = [System.Collections.Generic.List[string]]::new()

# 1. Files.
$expected = @(
    'MediaFileClassifier.Desktop.exe', 'hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll',                  # self-contained .NET
    'onnxruntime.dll', 'onnxruntime_providers_shared.dll', 'DirectML.dll',                                # ONNX Runtime, DirectML build
    'libSkiaSharp.dll', 'libHarfBuzzSharp.dll', 'av_libglesv2.dll',                                       # Avalonia rendering
    'e_sqlite3.dll',                                                                                      # SQLite
    'runtimes/win-x64/whisper.dll', 'runtimes/win-x64/ggml-whisper.dll',                                  # Whisper, CPU build
    'runtimes/win-x64/ggml-base-whisper.dll', 'runtimes/win-x64/ggml-cpu-whisper.dll',
    'libvlc/win-x64/libvlc.dll', 'libvlc/win-x64/libvlccore.dll', 'libvlc/win-x64/plugins',               # LibVLC
    'LICENSE', 'THIRD_PARTY_NOTICES.md', 'licenses/LGPL-2.1.txt', 'licenses/DirectML-LICENSE.txt'
)
foreach ($file in $expected) {
    if (-not (Test-Path (Join-Path $root $file))) { $failures.Add("Missing from the build: $file") }
}
$pluginCount = (Get-ChildItem (Join-Path $root 'libvlc/win-x64/plugins') -Recurse -File -ErrorAction SilentlyContinue | Measure-Object).Count
Write-Host ("Files: {0} of {1} expected entries present; {2} LibVLC plugins." -f ($expected.Count - ($failures | Where-Object { $_ -like 'Missing*' }).Count), $expected.Count, $pluginCount)
Write-Host 'FFmpeg is not bundled (D068): video analysis needs a local install and stays off here.'

# 2. Imports.
Write-Host "`nImports:"
& (Join-Path $PSScriptRoot 'Get-NativeImports.ps1') $root
if ($LASTEXITCODE -eq 2) { $failures.Add('Imports other than the Visual C++ runtime of onnxruntime and Whisper are missing or unreadable (see the table).') }

# 3. Start-up with a stripped environment.
$appData = Join-Path ([IO.Path]::GetTempPath()) ("mfc-clean-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $appData | Out-Null
$windows = $env:WINDIR
$startInfo = [Diagnostics.ProcessStartInfo]::new((Join-Path $root 'MediaFileClassifier.Desktop.exe'))
$startInfo.WorkingDirectory = $root
$startInfo.UseShellExecute = $false
$startInfo.ArgumentList.Add('--data-dir')
$startInfo.ArgumentList.Add($appData)
foreach ($name in 'DOTNET_ROOT', 'DOTNET_ROOT(x86)', 'DOTNET_MULTILEVEL_LOOKUP', 'DOTNET_gcServer') { $startInfo.Environment.Remove($name) | Out-Null }
$startInfo.Environment['PATH'] = "$windows\System32;$windows;$windows\System32\Wbem"
$process = [Diagnostics.Process]::Start($startInfo)
try {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $windowAfter = $null
    while ($watch.Elapsed.TotalSeconds -lt $WaitSeconds -and -not $process.HasExited) {
        $process.Refresh()
        if (-not $windowAfter -and $process.MainWindowHandle -ne 0) { $windowAfter = $watch.ElapsedMilliseconds }
        Start-Sleep -Milliseconds 100
    }
    if ($process.HasExited) { $failures.Add("The app exited during start-up with code $($process.ExitCode).") }
    elseif (-not $windowAfter) { $failures.Add("No main window within $WaitSeconds seconds.") }
    else { Write-Host ("`nStart-up: main window after {0} ms, still running after {1} s." -f $windowAfter, $WaitSeconds) }
} finally {
    if (-not $process.HasExited) { $process.Kill($true); $process.WaitForExit() }
}

$logDir = Join-Path $appData 'logs'
$log = Get-ChildItem $logDir -Filter *.log -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1
if (-not $log) { $failures.Add("No log file in $logDir.") }
else {
    $lines = Get-Content $log.FullName
    Write-Host "`nLog ($($log.Name)), native dependency and error lines:"
    $lines | Where-Object { $_ -match 'Native dependency|SkiaSharp|Hardware|LibVLC|ONNX|\[ERR\]|\[FTL\]' } | ForEach-Object { Write-Host "  $_" }
    if ($lines | Where-Object { $_ -match '\[(ERR|FTL)\]' }) { $failures.Add('The log has errors.') }
    foreach ($needed in 'SkiaSharp', 'LibVLC') {
        if (-not ($lines | Where-Object { $_ -match "Native dependency `"?${needed}`"?: available" })) { $failures.Add("The log doesn't show $needed as available.") }
    }
    if (-not ($lines | Where-Object { $_ -match 'Native dependency "?FFmpeg"?: unavailable' })) { Write-Host '  (FFmpeg was found on this machine; on a clean machine it is not.)' }
}

# 4. LoadLibrary of every native library.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class NativeLoader
{
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
    [DllImport("kernel32")] static extern bool FreeLibrary(IntPtr module);
    public static int Try(string path)
    {
        var module = LoadLibraryEx(path, IntPtr.Zero, 0x8); // LOAD_WITH_ALTERED_SEARCH_PATH: dependencies from the library's own folder
        if (module == IntPtr.Zero) return Marshal.GetLastWin32Error();
        FreeLibrary(module);
        return 0;
    }
}
'@
$natives = @(Get-ChildItem $root -File -Filter *.dll | Where-Object {
    $name = $_.Name
    $name -in 'onnxruntime.dll', 'DirectML.dll', 'libSkiaSharp.dll', 'libHarfBuzzSharp.dll', 'av_libglesv2.dll', 'e_sqlite3.dll'
})
$natives += Get-Item (Join-Path $root 'libvlc/win-x64/libvlccore.dll'), (Join-Path $root 'libvlc/win-x64/libvlc.dll') -ErrorAction SilentlyContinue
Write-Host "`nLoadLibrary:"
foreach ($native in $natives) {
    $code = [NativeLoader]::Try($native.FullName)
    # Error 126 on onnxruntime.dll is the known prerequisite: the Visual C++ Redistributable (user decision 2026-12-11).
    $prerequisite = $code -eq 126 -and $native.Name -eq 'onnxruntime.dll'
    Write-Host ('  {0,-24} {1}' -f $native.Name, $(if ($code -eq 0) { 'ok' } elseif ($prerequisite) { 'needs the Visual C++ Redistributable (error 126), expected on a clean machine; reported, not a failure' } else { "FAILED, error $code" }))
    if ($code -ne 0 -and -not $prerequisite) { $failures.Add("$($native.Name) doesn't load (error $code).") }
}
Remove-Item $appData -Recurse -Force -ErrorAction SilentlyContinue

if ($failures) { Write-Host "`nFAILED:"; $failures | ForEach-Object { Write-Host "  $_" }; exit 1 }
Write-Host "`nOK"
