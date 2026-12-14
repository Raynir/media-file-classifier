<#
.SYNOPSIS
    Builds the Windows release and publishes it as a GitHub Release (MFC-1023).

.DESCRIPTION
    Run from the repository root on the release's tag (docs/development-workflow.md, "Releases"). It:
      1. reads the version from <Version> in Directory.Build.props (the tag is v<version>);
      2. takes the release notes from the "## <version> — <date>" section of CHANGELOG.md;
      3. publishes the desktop app with the win-x64 publish profile (src/MediaFileClassifier.Desktop/Properties/PublishProfiles,
         self-contained), adds LICENSE, THIRD_PARTY_NOTICES.md and licenses/ (the LGPL-2.1 text for LibVLC and the
         DirectML licence, from tools/publish-release/licenses), and packs it with Velopack (New-Installer.ps1, MFC-863,
         D830): the installer MediaFileClassifier-<version>-win-x64-Setup.exe, the portable zip
         MediaFileClassifier-<version>-win-x64.zip, a SHA-256 file for both, and the update packages and feed
         (*.nupkg, releases.win.json, assets.win.json, RELEASES) that the app's updater reads later (E19-S05);
      4. records the size (MFC-861): zip and unpacked size and a breakdown by native library, in
         artifacts/release/<version>/size-report.md and as a "Download size" section at the end of the release notes;
         it warns when the zip grew more than 10% over the last row of docs/release-sizes.md;
      5. runs "gh release create" with the notes and those files.
    GitHub Actions is not used: this works from any machine that has the .NET SDK and an authenticated gh.

    A real release needs a clean working tree, HEAD on the tag v<version>, and that tag pushed to origin.
    -Draft and -DryRun skip those checks, so the whole flow can be tried before the tag exists.

.PARAMETER Version
    Overrides the version from Directory.Build.props. Only with -Draft or -DryRun.

.PARAMETER Section
    The CHANGELOG section to take the notes from. Defaults to the version. "Unreleased" works for a trial run.

.PARAMETER Draft
    Creates a draft release (visible only to people with write access), which can be published or deleted on GitHub.
    The tag is not created until the draft is published, so --target is the current commit, which must be pushed to origin.

.PARAMETER DryRun
    Builds and zips, then prints the gh command instead of running it.

.PARAMETER SkipBuild
    Reuses the packages from an earlier run in artifacts/release/<version>. Not for a real release.

.EXAMPLE
    pwsh tools/publish-release/New-Release.ps1 -DryRun
    pwsh tools/publish-release/New-Release.ps1 -Draft -Section Unreleased -Version 0.0.0-trial
    pwsh tools/publish-release/New-Release.ps1
#>
[CmdletBinding()]
param(
    [string] $Version,
    [string] $Section,
    [switch] $Draft,
    [switch] $DryRun,
    [switch] $SkipBuild
)

$ErrorActionPreference = 'Stop'
[System.Threading.Thread]::CurrentThread.CurrentCulture = [System.Globalization.CultureInfo]::InvariantCulture   # sizes print as 124.1, not 124,1
Set-Location (Resolve-Path (Join-Path $PSScriptRoot '..' '..'))

function Invoke-Native([string] $Command, [string[]] $Arguments) {
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Command $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

function Get-SizeReport([string] $PublishDir, [string] $Zip, [string] $Setup, [string] $Version) {
    $zipMb = (Get-Item $Zip).Length / 1MB
    $setupMb = (Get-Item $Setup).Length / 1MB
    $lines = @('| Part | Size (MB) |', '|---|---:|')
    $total = 0
    if (-not (Test-Path $PublishDir)) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [System.IO.Compression.ZipFile]::OpenRead((Resolve-Path $Zip).Path)
        try { $total = ($archive.Entries | Measure-Object Length -Sum).Sum } finally { $archive.Dispose() }
        $lines += '| (publish folder gone: total from the zip, no breakdown) | |'
    } else {
        $root = (Resolve-Path $PublishDir).Path
        $files = Get-ChildItem $root -Recurse -File
        $total = ($files | Measure-Object Length -Sum).Sum
        $parts = [ordered]@{
            'ONNX Runtime (onnxruntime*.dll)'             = { $_.Name -like 'onnxruntime*.dll' }
            'DirectML.dll'                                = { $_.Name -eq 'DirectML.dll' }
            'SkiaSharp, HarfBuzzSharp, ANGLE'             = { $_.Name -in 'libSkiaSharp.dll', 'libHarfBuzzSharp.dll', 'av_libglesv2.dll' }
            'SQLite (e_sqlite3.dll)'                      = { $_.Name -eq 'e_sqlite3.dll' }
            'LibVLC (libvlc/)'                            = { $_.FullName.StartsWith((Join-Path $root 'libvlc'), [StringComparison]::OrdinalIgnoreCase) }
            '.NET runtime (CLR, host, GC, diagnostics)'   = { $_.Name -match '^(coreclr|clrjit|clrgc|clrgcexp|clretwrc|hostfxr|hostpolicy|mscordaccore.*|mscordbi|mscorrc|msquic|createdump)\.(dll|exe)$' }
            'Managed assemblies (.NET libraries, app and packages)' = { $_.Extension -eq '.dll' }
            'Other files (licences, resources, settings)' = { $true }
        }
        $left = @($files)
        foreach ($name in $parts.Keys) {
            $match = $left | Where-Object $parts[$name]
            $left = @($left | Where-Object { $_ -notin $match })
            $lines += '| {0} | {1:N1} |' -f $name, (($match | Measure-Object Length -Sum).Sum / 1MB)
        }
    }
    $head = @("Media File Classifier $Version, win-x64 self-contained, ReadyToRun.", '', ('Installer: **{0:N1} MB**. Portable zip: **{1:N1} MB**. Unpacked: **{2:N1} MB**.' -f $setupMb, $zipMb, ($total / 1MB)), '')
    return @{ Text = ($head + $lines) -join [Environment]::NewLine; ZipMb = $zipMb; UnpackedMb = $total / 1MB }
}

$trial = $Draft -or $DryRun

# 1. Version and tag.
$declared = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if ($Version -and -not $trial) {
    throw 'Use -Version only with -Draft or -DryRun: a real release takes the version from Directory.Build.props.'
}
if (-not $Version) { $Version = $declared }
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') {
    throw "'$Version' is not a SemVer version (1.0.0, 1.1.0-rc.1)."
}
$tag = "v$Version"
$commit = (git rev-parse HEAD).Trim()

if (-not $trial) {
    if (git status --porcelain) { throw 'The working tree is not clean.' }
    $tagCommit = (git rev-parse --verify --quiet "refs/tags/$tag^{commit}")
    if (-not $tagCommit) { throw "Tag $tag doesn't exist. Tag the release first (docs/development-workflow.md)." }
    if ($tagCommit.Trim() -ne $commit) { throw "HEAD is not at tag $tag. Check out the tag." }
    $remote = git ls-remote --tags origin "refs/tags/$tag" "refs/tags/$tag^{}"
    if (-not $remote) { throw "Tag $tag isn't on origin. Push it first." }
    if (-not ($remote | Where-Object { $_ -like "$commit*" })) { throw "Tag $tag on origin points at a different commit than HEAD." }
}

# 2. Notes from the CHANGELOG.
if (-not $Section) { $Section = $Version }
$changelog = Get-Content CHANGELOG.md -Raw
$escaped = [regex]::Escape($Section)
$match = [regex]::Match($changelog, "(?ms)^## $escaped(?: — [^\r\n]*)?\r?\n(?<body>.*?)(?=^## |\z)")
if (-not $match.Success) { throw "CHANGELOG.md has no '## $Section' section." }
$notes = $match.Groups['body'].Value.Trim()
if (-not $notes) { throw "The '## $Section' section of CHANGELOG.md is empty." }

$output = Join-Path 'artifacts' 'release' $Version
$publishDir = Join-Path $output 'publish'
$installerDir = Join-Path $output 'installer'
$zipName = "MediaFileClassifier-$Version-win-x64.zip"
$zip = Join-Path $output $zipName
$setupName = "MediaFileClassifier-$Version-win-x64-Setup.exe"
$setup = Join-Path $output $setupName
$hashFile = Join-Path $output "MediaFileClassifier-$Version-win-x64.sha256"
$notesFile = Join-Path $output 'notes.md'
$licenseSource = Join-Path 'tools' 'publish-release' 'licenses'

# 3. Build and pack.
New-Item -ItemType Directory -Force $output | Out-Null
Set-Content -Path $notesFile -Value $notes -Encoding utf8
if (-not $SkipBuild) {
    Remove-Item $publishDir, $installerDir, $zip, $setup, $hashFile -Recurse -Force -ErrorAction SilentlyContinue
    Invoke-Native dotnet @('publish', 'src/MediaFileClassifier.Desktop', '-p:PublishProfile=win-x64', "-p:Version=$Version", '-o', $publishDir, '-v', 'q')
    foreach ($required in @('LICENSE', 'THIRD_PARTY_NOTICES.md', $licenseSource)) {
        if (-not (Test-Path $required)) { throw "$required is missing: the release zip must carry the licence texts." }
    }
    Copy-Item LICENSE, THIRD_PARTY_NOTICES.md -Destination $publishDir
    Copy-Item $licenseSource -Destination (Join-Path $publishDir 'licenses') -Recurse -Exclude 'README.md'
    # The delta is made against the latest release on GitHub, which "vpk download github" fetches first. A trial
    # version such as 0.0.0-trial isn't newer than that release, which vpk pack refuses, so it gets no delta.
    $downloadPrevious = -not $Version.Contains('-')
    & (Join-Path $PSScriptRoot 'New-Installer.ps1') -PublishDir $publishDir -Version $Version -OutputDir $installerDir -ReleaseNotes $notesFile -DownloadPrevious:$downloadPrevious
    Copy-Item (Join-Path $installerDir 'MediaFileClassifier.App-win-Portable.zip') $zip
    Copy-Item (Join-Path $installerDir 'MediaFileClassifier.App-win-Setup.exe') $setup
}
foreach ($file in $zip, $setup) {
    if (-not (Test-Path $file)) { throw "$file doesn't exist. Run without -SkipBuild." }
}
# This version's update packages and the feed, as "vpk upload github" would upload them. Not the previous release's
# full package, which only served as the delta's base.
$feed = @(Get-ChildItem $installerDir -File | Where-Object {
        $_.Name -in 'releases.win.json', 'assets.win.json', 'RELEASES' -or $_.Name -like "*-$Version-full.nupkg" -or $_.Name -like "*-$Version-delta.nupkg"
    } | ForEach-Object FullName)
$size = Get-SizeReport $publishDir $zip $setup $Version
Set-Content -Path (Join-Path $output 'size-report.md') -Value $size.Text -Encoding utf8
Add-Content -Path $notesFile -Value ([Environment]::NewLine + [Environment]::NewLine + '### Requirements' + [Environment]::NewLine + [Environment]::NewLine + 'Windows 11 x64. No .NET install is needed. Run the Setup.exe: it installs for your Windows account only, without administrator rights, and starts the app. If the [Visual C++ Redistributable 2015-2022 (x64)](https://aka.ms/vs/17/release/vc_redist.x64.exe) that model analysis needs is missing, Setup installs it first, which asks for administrator approval once. The portable zip runs from any folder and needs that runtime installed by hand. The build is not signed yet, so Windows SmartScreen may warn: choose More info, then Run anyway. Video analysis needs FFmpeg installed separately (docs/native-dependencies.md).' + [Environment]::NewLine + [Environment]::NewLine + '### Download size' + [Environment]::NewLine + [Environment]::NewLine + $size.Text) -Encoding utf8
$notes = Get-Content $notesFile -Raw
Write-Host $size.Text
$current = [version]($Version -replace '-.*$', '')
$history = Get-Content (Join-Path 'docs' 'release-sizes.md') -ErrorAction SilentlyContinue |
    Where-Object { $_ -match '^\|\s*\d+\.\d+\.\d+' } |
    Where-Object { [version](($_ -split '\|')[1].Trim() -replace '-.*$', '') -lt $current } |
    Sort-Object { [version](($_ -split '\|')[1].Trim() -replace '-.*$', '') }
if ($history) {
    $last = ($history | Select-Object -Last 1) -split '\|' | ForEach-Object { $_.Trim() }
    $previous = [double]($last[2] -replace '[^\d.,]', '' -replace ',', '.')
    if ($previous -gt 0 -and $size.ZipMb -gt $previous * 1.1) {
        Write-Warning ('The zip grew {0:P0} over {1} ({2:N1} MB to {3:N1} MB). Check the breakdown above, then add the row to docs/release-sizes.md.' -f ($size.ZipMb / $previous - 1), $last[1], $previous, $size.ZipMb)
    }
}
Write-Host ('Add to docs/release-sizes.md: | {0} | {1:N1} | {2:N1} | <what changed> |' -f $Version, $size.ZipMb, $size.UnpackedMb)
$hashLines = foreach ($file in $setup, $zip) {
    $hash = (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
    '{0}: {1:N1} MB, sha256 {2}' -f (Split-Path $file -Leaf), ((Get-Item $file).Length / 1MB), $hash | Write-Host
    "$hash  $(Split-Path $file -Leaf)"
}
Set-Content -Path $hashFile -Value $hashLines -Encoding ascii

# 4. The release.
$ghArguments = @('release', 'create', $tag, $setup, $zip, $hashFile) + $feed + @('--title', "Media File Classifier $Version", '--notes-file', $notesFile)
if ($Version -match '-') { $ghArguments += '--prerelease' }
if ($Draft) { $ghArguments += @('--draft', '--target', $commit) } else { $ghArguments += '--verify-tag' }

if ($DryRun) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [System.IO.Compression.ZipFile]::OpenRead((Resolve-Path $zip).Path)
    try {
        Write-Host "`nPortable zip contents (top-level files other than libraries, and licenses/):"
        $archive.Entries |
            Where-Object { ($_.FullName -notmatch '/.+/' -and $_.FullName -notmatch '\.(dll|pdb|json)$') -or $_.FullName -like 'current/licenses/*' } |
            ForEach-Object { Write-Host ('  {0,12:N0}  {1}' -f $_.Length, $_.FullName) }
        Write-Host ('  ({0} entries in all)' -f $archive.Entries.Count)
    } finally { $archive.Dispose() }
    Write-Host "`nDry run. Notes ($notesFile):`n"
    Write-Host $notes
    Write-Host "`nWould run: gh $($ghArguments -join ' ')"
    return
}

Invoke-Native gh $ghArguments
Write-Host "`nCreated release $tag$(if ($Draft) { ' (draft)' })."
