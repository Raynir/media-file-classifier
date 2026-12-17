<#
.SYNOPSIS
    Builds a Velopack installer and a delta update from two git refs (spike MFC-169, prototype only).

.DESCRIPTION
    For each ref (default v1.4.1, then v1.5.0) it checks the ref out into a temporary git worktree, publishes the
    desktop app self-contained for win-x64 (the same dotnet publish arguments as tools/publish-release/New-Release.ps1),
    and packs it with "vpk pack" into one releases folder. Packing the second version next to the first makes vpk
    write a delta package as well, so the folder ends up with:
      <PackId>-win-Setup.exe        the installer of the newest version
      <PackId>-win-Portable.zip     the portable zip of the newest version
      <PackId>-<v>-full.nupkg       a full package per version
      <PackId>-<v2>-delta.nupkg     the delta from the first to the second version
      releases.win.json             the feed an UpdateManager reads
    and keeps each version's installer as <Output>\<PackId>-<v>-Setup.exe for the update test (Test-VelopackSpike.ps1),
    and prints their sizes.

    The app does not reference the Velopack SDK yet (that is E19-S02/S05 work). Velopack runs the app with hook
    arguments (--veloapp-install, --veloapp-uninstall, ...) during install, update and uninstall, and an app without
    VelopackApp.Build().Run() opens its main window for them and is killed after 60 s. So, in the temporary worktree
    only, the script adds the Velopack package (-VelopackVersion) and that call as the first line of Main. Nothing in
    this repository's src/ changes.

    The pack id must not be "MediaFileClassifier": Velopack installs into %LOCALAPPDATA%\<PackId> and deletes that
    whole folder on uninstall, and %LOCALAPPDATA%\MediaFileClassifier holds the user's settings, logs and models.

    Needs the .NET SDK and the vpk tool ("dotnet tool install -g vpk").

.EXAMPLE
    pwsh tools/installer-spike/New-VelopackSpike.ps1
    pwsh tools/installer-spike/New-VelopackSpike.ps1 -Refs v1.5.0, HEAD -Versions 1.5.0, 1.6.0-spike.1
#>
[CmdletBinding()]
param(
    [string[]] $Refs = @('v1.4.1', 'v1.5.0'),
    [string[]] $Versions = @('1.4.1', '1.5.0'),
    [string] $PackId = 'MediaFileClassifier.Spike',
    [string] $Output = (Join-Path 'artifacts' 'installer-spike'),
    [string] $Channel = 'win',
    [string] $VelopackVersion = '1.2.161'
)

$ErrorActionPreference = 'Stop'
Set-Location (Resolve-Path (Join-Path $PSScriptRoot '..' '..'))

if ($Refs.Count -ne $Versions.Count) { throw '-Refs and -Versions need the same number of items.' }
if ($PackId -eq 'MediaFileClassifier') { throw 'The pack id must differ from the app-data folder name (see the description).' }
if (-not (Get-Command vpk -ErrorAction SilentlyContinue)) { throw 'vpk is missing: dotnet tool install -g vpk' }

function Invoke-Native([string] $Command, [string[]] $Arguments) {
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command $($Arguments -join ' ') failed with exit code $LASTEXITCODE." }
}

# Adds the Velopack SDK to the temporary worktree: the package and VelopackApp.Build().Run() first in Main.
function Add-VelopackSdk([string] $Source) {
    $props = Join-Path $Source 'Directory.Packages.props'
    $text = Get-Content $props -Raw
    $text = $text -replace '(?s)(<PackageVersion Include="Avalonia" [^>]*/>)', "`$1`n    <PackageVersion Include=`"Velopack`" Version=`"$VelopackVersion`" />"
    Set-Content $props $text -NoNewline
    $project = Join-Path $Source 'src/MediaFileClassifier.Desktop/MediaFileClassifier.Desktop.csproj'
    $text = Get-Content $project -Raw
    $text = $text -replace '(<PackageReference Include="Avalonia.Desktop" />)', "`$1`n    <PackageReference Include=`"Velopack`" />"
    Set-Content $project $text -NoNewline
    $program = Join-Path $Source 'src/MediaFileClassifier.Desktop/Program.cs'
    $text = Get-Content $program -Raw
    $text = $text -replace '(public static int Main\(string\[\] args\)\r?\n    \{)', "`$1`n        Velopack.VelopackApp.Build().Run();"
    if ($text -notmatch 'VelopackApp\.Build\(\)\.Run\(\)') { throw "Couldn't add VelopackApp.Build().Run() to $program." }
    Set-Content $program $text -NoNewline
}

$releases = Join-Path $Output 'releases'
$artifacts = [IO.Path]::GetFullPath('artifacts') + [IO.Path]::DirectorySeparatorChar
if (-not [IO.Path]::GetFullPath($Output).StartsWith($artifacts, [StringComparison]::OrdinalIgnoreCase)) {
    throw "-Output must be under $artifacts, because the script deletes it first."
}
Remove-Item $Output -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $releases | Out-Null
$releases = (Resolve-Path $releases).Path

for ($i = 0; $i -lt $Refs.Count; $i++) {
    $ref = $Refs[$i]
    $version = $Versions[$i]
    $source = Join-Path ([IO.Path]::GetTempPath()) "mfc-installer-spike-$version"
    $publish = Join-Path ([IO.Path]::GetTempPath()) "mfc-installer-spike-$version-publish"
    git worktree remove --force $source 2>$null
    Remove-Item $source, $publish -Recurse -Force -ErrorAction SilentlyContinue
    git worktree prune
    Invoke-Native git @('worktree', 'add', '--detach', $source, $ref)
    try {
        Add-VelopackSdk $source
        Write-Host "Publishing $ref as $version"
        Invoke-Native dotnet @('publish', (Join-Path $source 'src/MediaFileClassifier.Desktop'), '-c', 'Release', '-r', 'win-x64',
            '--self-contained', "-p:Version=$version", '-o', $publish, '-v', 'q')
        foreach ($file in 'LICENSE', 'THIRD_PARTY_NOTICES.md') {
            if (Test-Path (Join-Path $source $file)) { Copy-Item (Join-Path $source $file) $publish }
        }
        $size = (Get-ChildItem $publish -Recurse -File | Measure-Object Length -Sum).Sum
        '{0}: publish folder {1:N1} MB' -f $version, ($size / 1MB) | Write-Host

        Write-Host "Packing $version"
        Invoke-Native vpk @('pack', '--packId', $PackId, '--packVersion', $version, '--packDir', $publish,
            '--mainExe', 'MediaFileClassifier.Desktop.exe', '--packTitle', 'Media File Classifier (spike)',
            '--packAuthors', 'Raynir', '--channel', $Channel, '--runtime', 'win-x64', '--outputDir', $releases,
            '--shortcuts', 'StartMenuRoot', '--yes')
        # Keep each version's installer: the update test installs the first version, then updates it.
        Copy-Item (Join-Path $releases "$PackId-$Channel-Setup.exe") (Join-Path $Output "$PackId-$version-Setup.exe")
    }
    finally {
        dotnet build-server shutdown | Out-Null
        git worktree remove --force $source 2>$null
        Remove-Item $source -Recurse -Force -ErrorAction SilentlyContinue
        git worktree prune
        Remove-Item $publish -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host ''
Get-ChildItem $releases -File | Sort-Object Name |
    ForEach-Object { '{0,-55} {1,10:N1} MB' -f $_.Name, ($_.Length / 1MB) } | Write-Host
