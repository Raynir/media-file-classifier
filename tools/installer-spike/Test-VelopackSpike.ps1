<#
.SYNOPSIS
    Installs, starts, delta-updates and uninstalls the spike build from New-VelopackSpike.ps1 (spike MFC-169).

.DESCRIPTION
    Runs on the current user account, without elevation. Steps:
      1. records the app-data folder %LOCALAPPDATA%\MediaFileClassifier (the names of every file outside logs\);
      2. runs the first version's Setup.exe --silent and checks the install folder, the Start menu shortcut and the
         per-user uninstall entry (HKCU, so no admin rights);
      3. starts the installed app, checks that its main window opens, and closes it;
      4. applies the delta update the way the Velopack SDK's UpdateManager does: copies the delta into the install's
         packages folder, rebuilds the next full package with "Update.exe patch" and applies it with "Update.exe apply";
         then checks the installed exe's version and starts the app again;
      5. uninstalls with "Update.exe uninstall --silent" and checks that the install folder, shortcut and uninstall
         entry are gone while the app-data folder is unchanged.

    Steps 3 and 4 start the app with --data-dir on a temporary folder, so the real app data isn't touched; Setup.exe
    --silent doesn't start the app. Step 5 compares the app-data file list
    before and after.

.EXAMPLE
    pwsh tools/installer-spike/Test-VelopackSpike.ps1
#>
[CmdletBinding()]
param(
    [string] $PackId = 'MediaFileClassifier.Spike',
    [string] $From = '1.4.1',
    [string] $To = '1.5.0',
    [string] $Output = (Join-Path 'artifacts' 'installer-spike'),
    [switch] $SkipAppStart
)

$ErrorActionPreference = 'Stop'
if ($PackId -eq 'MediaFileClassifier') { throw 'The pack id must differ from the app-data folder name: uninstall deletes %LOCALAPPDATA%\<PackId>.' }
Set-Location (Resolve-Path (Join-Path $PSScriptRoot '..' '..'))

$root = Join-Path $env:LOCALAPPDATA $PackId
$appData = Join-Path $env:LOCALAPPDATA 'MediaFileClassifier'
$exeName = 'MediaFileClassifier.Desktop.exe'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'Media File Classifier (spike).lnk'
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$PackId"
$releases = (Resolve-Path (Join-Path $Output 'releases')).Path
$dataDir = Join-Path ([IO.Path]::GetTempPath()) 'mfc-installer-spike-data'
Remove-Item $dataDir -Recurse -Force -ErrorAction SilentlyContinue
$results = [ordered]@{}

function Check([string] $Name, [bool] $Passed, [string] $Detail = '') {
    $results[$Name] = if ($Passed) { 'pass' } else { 'FAIL' }
    '{0,-4} {1}{2}' -f $results[$Name], $Name, ($(if ($Detail) { " ($Detail)" } else { '' })) | Write-Host
}

# Update.exe is a GUI-subsystem program, so "& Update.exe" returns at once; wait for it and return its exit code.
function Invoke-Update([string] $Exe, [string[]] $Arguments) {
    $quoted = $Arguments | ForEach-Object { if ($_ -match '\s') { "`"$_`"" } else { $_ } }
    (Start-Process $Exe -ArgumentList $quoted -Wait -PassThru -WindowStyle Hidden).ExitCode
}

function Get-AppDataSnapshot {
    if (-not (Test-Path $appData)) { return @() }
    Get-ChildItem $appData -Recurse -File |
        Where-Object { -not $_.FullName.StartsWith((Join-Path $appData 'logs') + '\', [StringComparison]::OrdinalIgnoreCase) } |
        ForEach-Object { $_.FullName.Substring($appData.Length) } |
        Sort-Object
}

function Test-AppStarts([string] $Label) {
    if ($SkipAppStart) { Write-Host "skip $Label (-SkipAppStart)"; return }
    Get-Process ($exeName -replace '\.exe$') -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root\*" } | Stop-Process -Force
    $process = Start-Process (Join-Path $root 'current' $exeName) -ArgumentList '--data-dir', "`"$dataDir`"" -PassThru
    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $deadline -and -not $process.HasExited -and $process.MainWindowHandle -eq 0) {
        Start-Sleep -Milliseconds 500
        $process.Refresh()
    }
    $title = $process.MainWindowTitle
    Check $Label ((-not $process.HasExited) -and $process.MainWindowHandle -ne 0) "window '$title'"
    if (-not $process.HasExited) {
        $process.CloseMainWindow() | Out-Null
        if (-not $process.WaitForExit(15000)) { $process.Kill() }
    }
}

if (Test-Path $root) { throw "$root exists: uninstall the earlier spike install first." }
$elevated = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
Check 'runs without elevation' (-not $elevated)
$before = Get-AppDataSnapshot

# 2. Install.
$setup = Join-Path $Output "$PackId-$From-Setup.exe"
$setupManifest = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($setup)) -match 'requestedExecutionLevel\s+level="asInvoker"'
Check 'Setup.exe manifest asks for no elevation (asInvoker)' $setupManifest
$watch = [Diagnostics.Stopwatch]::StartNew()
$install = Start-Process $setup -ArgumentList '--silent' -PassThru -Wait
Check "install $From exit code 0" ($install.ExitCode -eq 0) ('{0:N1} s' -f $watch.Elapsed.TotalSeconds)
# Setup.exe --silent doesn't start the app (an interactive install does). Close it if it runs anyway.
# Passing "-- --data-dir <dir>" to Setup.exe made it hang without logging anything, so it isn't used.
Start-Sleep -Seconds 2
Get-Process ($exeName -replace '\.exe$') -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root\*" } | Stop-Process -Force
$exe = Join-Path $root 'current' $exeName
Check 'installed under %LOCALAPPDATA%' (Test-Path $exe) $root
Check "installed version is $From" ((Get-Item $exe).VersionInfo.ProductVersion -like "$From*") (Get-Item $exe).VersionInfo.ProductVersion
Check 'Start menu shortcut' (Test-Path $shortcut) $shortcut
Check 'per-user uninstall entry (HKCU)' (Test-Path $uninstallKey)
'install folder: {0:N1} MB' -f ((Get-ChildItem $root -Recurse -File | Measure-Object Length -Sum).Sum / 1MB) | Write-Host

# 3. Start.
Test-AppStarts "app $From starts"

# 4. Delta update.
$packages = Join-Path $root 'packages'
$update = Join-Path $root 'Update.exe'
$delta = Join-Path $releases "$PackId-$To-delta.nupkg"
$base = Get-ChildItem $packages -Filter "$PackId-$From-full.nupkg" | Select-Object -First 1
Check 'installed full package kept as delta base' ($null -ne $base) $packages
Copy-Item $delta $packages
$next = Join-Path $packages "$PackId-$To-full.nupkg"
$watch.Restart()
$code = Invoke-Update $update @('patch', '--old', $base.FullName, '--delta', (Join-Path $packages (Split-Path $delta -Leaf)), '--output', $next)
Check 'delta patch rebuilds the next full package' (($code -eq 0) -and (Test-Path $next)) ('{0:N1} s' -f $watch.Elapsed.TotalSeconds)
$watch.Restart()
$code = Invoke-Update $update @('apply', '--silent', '--norestart', '--package', $next)
Check "apply $To exit code 0" ($code -eq 0) ('{0:N1} s' -f $watch.Elapsed.TotalSeconds)
Check "installed version is $To" ((Get-Item $exe).VersionInfo.ProductVersion -like "$To*") (Get-Item $exe).VersionInfo.ProductVersion
Test-AppStarts "app $To starts after the update"

# 5. Uninstall.
$uninstallUpdate = Join-Path ([IO.Path]::GetTempPath()) 'mfc-spike-Update.exe'
Copy-Item $update $uninstallUpdate -Force
$watch.Restart()
$code = Invoke-Update $uninstallUpdate @('uninstall', '--silent', '--rootDir', $root)
Check 'uninstall exit code 0' ($code -eq 0) ('{0:N1} s' -f $watch.Elapsed.TotalSeconds)
# Update.exe finishes the removal from a detached process; wait for the folder to go.
$deadline = (Get-Date).AddSeconds(30)
while ((Get-Date) -lt $deadline -and (Test-Path $root)) { Start-Sleep -Milliseconds 500 }
Check 'install folder removed' (-not (Test-Path $root))  $(if (Test-Path $root) { 'left: ' + ((Get-ChildItem $root -Name) -join ', ') } else { 'gone' })
Check 'Start menu shortcut removed' (-not (Test-Path $shortcut))
Check 'uninstall entry removed' (-not (Test-Path $uninstallKey))
$after = Get-AppDataSnapshot
$diff = Compare-Object $before $after
Check 'app data kept: same files (outside logs)' (($null -eq $diff) -and $before.Count -gt 0) "$($before.Count) files before, $($after.Count) after"
Remove-Item $uninstallUpdate, $dataDir -Recurse -Force -ErrorAction SilentlyContinue

Write-Host ''
$failed = @($results.Values | Where-Object { $_ -ne 'pass' }).Count
"$($results.Count - $failed) of $($results.Count) checks passed" | Write-Host
exit $failed
