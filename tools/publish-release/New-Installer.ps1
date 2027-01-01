<#
.SYNOPSIS
    Packs a published build into the Velopack installer, update packages and portable zip (MFC-863, D830).

.DESCRIPTION
    Runs "vpk pack" on a publish folder made with the win-x64 publish profile (it must already hold LICENSE,
    THIRD_PARTY_NOTICES.md and licenses/). New-Release.ps1 calls it after the publish; the release workflow (MFC-166)
    can call it the same way. It writes into -OutputDir:
      - MediaFileClassifier.App-win-Setup.exe: the per-user installer (no administrator rights, D831). It installs into
        %LOCALAPPDATA%\MediaFileClassifier.App, adds a Start menu shortcut and starts the app. If the Visual C++
        2015-2022 x64 runtime is missing (D828), it installs it first, which shows one UAC prompt. It has no folder
        page: "Setup.exe --installto <folder>\MediaFileClassifier" installs elsewhere (always into its own subfolder,
        because uninstall deletes the install folder). No MSI: Velopack's has no folder page either (MFC-1159);
      - MediaFileClassifier.App-<version>-full.nupkg, and -delta.nupkg when an older release is in -OutputDir;
      - MediaFileClassifier.App-win-Portable.zip: runs from any folder, no install;
      - releases.win.json, assets.win.json, RELEASES: the update feed that the app reads later (E19-S05).
    A delta needs the previous release's full package in -OutputDir: -DownloadPrevious fetches it from GitHub
    Releases first ("vpk download github"). Releases before 1.6.0 have no Velopack packages, so there is none to fetch.
    When the latest release of the channel is not older than -Version (a hotfix of an older line, such as 1.5.1 after
    1.6.0), vpk pack would refuse it, so the download is dropped and only the full package is built (MFC-166).

.PARAMETER PublishDir
    The publish folder.

.PARAMETER Version
    The SemVer version, e.g. 1.6.0 or 1.6.0-rc.1.

.PARAMETER OutputDir
    Where the packages go (the Velopack releases folder). Created if missing.

.PARAMETER ReleaseNotes
    A Markdown file with the release notes, stored in the package for the in-app update prompt.

.PARAMETER DownloadPrevious
    Downloads the latest release of -Channel from -RepoUrl into -OutputDir first, so a delta can be made.

.PARAMETER Channel
    The Velopack channel. "win" (Velopack's default on Windows) is the stable channel; "beta" is for prereleases
    (MFC-166).

.PARAMETER Prerelease
    With -DownloadPrevious: fetch the latest prerelease ("vpk download github --pre") instead of the latest stable one.

.PARAMETER RepoUrl
    The GitHub repository the previous release comes from. Defaults to the repository the workflow runs in, else
    Raynir/media-file-classifier. GH_TOKEN, when set, is passed to vpk so the download isn't rate-limited.

.EXAMPLE
    pwsh tools/publish-release/New-Installer.ps1 -PublishDir artifacts/release/1.6.0/publish -Version 1.6.0 -OutputDir artifacts/release/1.6.0/installer
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $PublishDir,
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $OutputDir,
    [string] $ReleaseNotes,
    [switch] $DownloadPrevious,
    [string] $Channel = 'win',
    [switch] $Prerelease,
    [string] $RepoUrl
)

$ErrorActionPreference = 'Stop'
if (-not $RepoUrl) {
    $RepoUrl = if ($env:GITHUB_REPOSITORY) { "$env:GITHUB_SERVER_URL/$env:GITHUB_REPOSITORY" } else { 'https://github.com/Raynir/media-file-classifier' }
}

# The pack id must not be "MediaFileClassifier": Velopack deletes %LOCALAPPDATA%\<packId> on uninstall, and
# %LOCALAPPDATA%\MediaFileClassifier holds the app data (D831, D832).
$packId = 'MediaFileClassifier.App'
$mainExe = 'MediaFileClassifier.Desktop.exe'

function Invoke-Native([string] $Command, [string[]] $Arguments) {
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Command $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

if (-not (Get-Command vpk -ErrorAction SilentlyContinue)) {
    throw 'vpk is missing. Install the version that matches the Velopack package: dotnet tool install -g vpk --version <version>'
}

# vpk and the Velopack package in the app should be the same version.
$root = Resolve-Path (Join-Path $PSScriptRoot '..' '..')
$sdkVersion = ([xml](Get-Content (Join-Path $root 'Directory.Packages.props') -Raw)).Project.ItemGroup.PackageVersion |
    Where-Object { $_.Include -eq 'Velopack' } | ForEach-Object { $_.Version } | Select-Object -First 1
$vpkVersion = [regex]::Match((vpk -H 2>&1 | Out-String), 'Velopack CLI ([^\s,+]+)').Groups[1].Value
if (-not $sdkVersion) { throw 'Directory.Packages.props has no Velopack PackageVersion.' }
if (-not $vpkVersion) { throw "Couldn't read the vpk version from 'vpk -H'; it must be $sdkVersion." }
if ($vpkVersion -ne $sdkVersion) {
    throw "vpk is $vpkVersion but the app references Velopack $sdkVersion. Run: dotnet tool update -g vpk --version $sdkVersion"
}

if (-not (Test-Path (Join-Path $PublishDir $mainExe))) { throw "$PublishDir has no $mainExe. Publish first." }
foreach ($required in 'LICENSE', 'THIRD_PARTY_NOTICES.md', 'licenses') {
    if (-not (Test-Path (Join-Path $PublishDir $required))) { throw "$PublishDir has no ${required}: the packages must carry the licence texts." }
}

New-Item -ItemType Directory -Force $OutputDir | Out-Null

if ($DownloadPrevious) {
    # Into a folder of its own first, so a release that can't be the delta's base never reaches -OutputDir.
    $previousDir = Join-Path $OutputDir '.previous'
    Remove-Item $previousDir -Recurse -Force -ErrorAction SilentlyContinue
    $download = @('download', 'github', '--repoUrl', $RepoUrl, '--channel', $Channel, '--outputDir', $previousDir)
    if ($Prerelease) { $download += '--pre' }
    if ($env:GH_TOKEN) { $download += @('--token', $env:GH_TOKEN) }
    # Not Invoke-Native: its error message would print the token. Fails when the repository has no Velopack release
    # of the channel yet (every release before 1.6.0): then there is no delta.
    & vpk @download
    if ($LASTEXITCODE -ne 0) {
        Write-Warning "No earlier $Channel release to make a delta from. Only the full package is built."
    } elseif (Test-Path $previousDir) {
        $current = [System.Management.Automation.SemanticVersion] $Version
        $notOlder = @(Get-ChildItem $previousDir -File -Filter "$packId-*-full.nupkg" | Where-Object {
                [System.Management.Automation.SemanticVersion] ($_.Name.Substring($packId.Length + 1) -replace "(-$Channel)?-full\.nupkg$", '') -ge $current
            })
        if ($notOlder) {
            Write-Warning "The latest $Channel release ($($notOlder[0].Name)) is not older than $Version (a hotfix of an older line?). No delta: only the full package is built."
        } else {
            Get-ChildItem $previousDir -File | Move-Item -Destination $OutputDir -Force
        }
    }
    Remove-Item $previousDir -Recurse -Force -ErrorAction SilentlyContinue
}

$icon = Join-Path $root 'src' 'MediaFileClassifier.Desktop' 'Assets' 'app.ico'
$arguments = @(
    'pack', '--packId', $packId, '--packVersion', $Version, '--packDir', $PublishDir, '--mainExe', $mainExe,
    '--packTitle', 'Media File Classifier', '--icon', $icon, '--packAuthors', 'Raynir', '--runtime', 'win-x64', '--channel', $Channel,
    '--outputDir', $OutputDir,
    # A Start menu shortcut only; no desktop shortcut (user decision 2026-12-12).
    '--shortcuts', 'StartMenuRoot',
    # ONNX Runtime needs the VC++ runtime (D828). Setup.exe installs it when missing.
    '--framework', 'vcredist143-x64',
    '--yes')
if ($ReleaseNotes) { $arguments += @('--releaseNotes', $ReleaseNotes) }
Invoke-Native vpk $arguments

Get-ChildItem $OutputDir -File | Sort-Object Name |
    ForEach-Object { '{0,-55} {1,10:N1} MB' -f $_.Name, ($_.Length / 1MB) } | Write-Host
