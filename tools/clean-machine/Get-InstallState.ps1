<#
.SYNOPSIS
    Prints what the installer left on this machine, for the installer test matrix (MFC-867, docs/installer-test-matrix.md).

.DESCRIPTION
    Read-only. Reports, for the current Windows account: the install folder (%LOCALAPPDATA%\MediaFileClassifier.App, D831)
    and its version, the Start menu and desktop shortcuts, the uninstall entry, the app data folder
    (%LOCALAPPDATA%\MediaFileClassifier) with its file count and size, the Visual C++ runtime, whether this PowerShell
    runs elevated, and, with -Library, whether a library folder is still there. Paste the output into the results.
    Runs on Windows PowerShell 5.1, so a fresh VM needs nothing installed.

.PARAMETER Library
    A library folder to check (the folder chosen when the library was created).

.PARAMETER InstallDir
    The install folder, when Setup.exe --installto put it elsewhere.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File Get-InstallState.ps1 -Library "$env:USERPROFILE\Pictures\Test library"
#>
[CmdletBinding()]
param(
    [string] $Library,
    [string] $InstallDir = (Join-Path $env:LOCALAPPDATA 'MediaFileClassifier.App')
)

$ErrorActionPreference = 'Stop'

function Get-FolderSummary([string] $Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return 'missing' }
    $files = @(Get-ChildItem -LiteralPath $Path -Recurse -File -Force -ErrorAction SilentlyContinue)
    $bytes = ($files | Measure-Object Length -Sum).Sum
    return ('present, {0} files, {1:N1} MB' -f $files.Count, ($bytes / 1MB))
}

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$elevated = ([Security.Principal.WindowsPrincipal] $identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$admins = @(Get-LocalGroupMember -SID 'S-1-5-32-544' -ErrorAction SilentlyContinue | ForEach-Object Name)
$isAdmin = $admins -contains $identity.Name

$version = 'n/a'
$sqVersion = Join-Path $InstallDir 'current\sq.version'
if (Test-Path -LiteralPath $sqVersion) {
    $version = ([xml](Get-Content -LiteralPath $sqVersion -Raw)).package.metadata.version
}

$startMenu = Join-Path ([Environment]::GetFolderPath('Programs')) 'Media File Classifier.lnk'
$desktop = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Media File Classifier.lnk'
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MediaFileClassifier.App'
$uninstall = if (Test-Path $uninstallKey) { (Get-ItemProperty $uninstallKey).DisplayName + ', ' + (Get-ItemProperty $uninstallKey).DisplayVersion } else { 'missing' }
$machineUninstall = @(Get-ChildItem 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall' -ErrorAction SilentlyContinue |
    Where-Object { (Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue).DisplayName -like 'Media File Classifier*' }).Count

$vcKey = 'HKLM:\SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\X64'
$vc = if (Test-Path $vcKey) { 'installed, ' + (Get-ItemProperty $vcKey).Version } else { 'missing' }

$dataDir = Join-Path $env:LOCALAPPDATA 'MediaFileClassifier'
$rows = [ordered]@{
    'Date'                          = (Get-Date -Format 'yyyy-MM-dd HH:mm')
    'Windows'                       = (Get-CimInstance Win32_OperatingSystem).Caption + ' ' + (Get-CimInstance Win32_OperatingSystem).BuildNumber
    'Account'                       = $identity.Name + $(if ($isAdmin) { ' (Administrators group)' } else { ' (standard user)' })
    'This shell elevated'           = $elevated
    'VC++ 2015-2022 x64 runtime'    = $vc
    'Install folder'                = "$InstallDir : " + (Get-FolderSummary $InstallDir)
    'Installed version'             = $version
    'Start menu shortcut'           = Test-Path -LiteralPath $startMenu
    'Desktop shortcut'              = Test-Path -LiteralPath $desktop
    'Uninstall entry (HKCU)'        = $uninstall
    'Machine-wide entries (HKLM)'   = $machineUninstall
    'App data'                      = "$dataDir : " + (Get-FolderSummary $dataDir)
    'App data settings.json'        = Test-Path -LiteralPath (Join-Path $dataDir 'settings.json')
    'App data models'               = Get-FolderSummary (Join-Path $dataDir 'models')
    'App running'                   = [bool](Get-Process MediaFileClassifier.Desktop -ErrorAction SilentlyContinue)
}
if ($Library) {
    $rows['Library folder'] = "$Library : " + (Get-FolderSummary $Library)
}

$rows.GetEnumerator() | ForEach-Object { '{0,-30} {1}' -f $_.Key, $_.Value }
