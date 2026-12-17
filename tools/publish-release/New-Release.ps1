<#
.SYNOPSIS
    Builds the Windows release and publishes it as a GitHub Release (MFC-1023, MFC-166).

.DESCRIPTION
    The release workflow (.github/workflows/release.yml) runs this with -Tag when a version tag is pushed: that is the
    canonical way to release (docs/development-workflow.md, "Releases"). Locally, -DryRun builds the same packages
    without publishing (the clean-VM tests use them). It:
      1. takes the version from the tag (v1.6.0 is 1.6.0; without -Tag, v<Version of Directory.Build.props>). Outside
         test tags, the version without its prerelease suffix must equal <Version> in Directory.Build.props, so a
         forgotten bump can't ship. A suffix (1.6.0-beta.1) makes a GitHub prerelease in the Velopack channel "beta";
         otherwise the channel is "win". A test tag v0.<x>.<y>[-<text>] (major version 0, e.g. v0.0.1-ci-test.1) always stays a draft and takes
         the Unreleased notes. Velopack refuses versions below 0.0.1;
      2. takes the release notes from the "## <version> — <date>" section of RELEASE-NOTES.md (the short, user-facing
         notes; CHANGELOG.md is the developer log and is not used), and fails without one. A test version with an empty
         Unreleased section gets the line "Test build.";
      3. publishes the desktop app with the win-x64 publish profile (src/MediaFileClassifier.Desktop/Properties/PublishProfiles,
         self-contained), adds LICENSE, THIRD_PARTY_NOTICES.md and licenses/ (the LGPL-2.1 text for LibVLC and the
         DirectML licence, from tools/publish-release/licenses), and packs it with Velopack (New-Installer.ps1, MFC-863,
         D830): the installer MediaFileClassifier-<version>-win-x64-Setup.exe, the portable zip
         MediaFileClassifier-<version>-win-x64.zip, a SHA-256 file for both, and the update packages and feed
         (*.nupkg, releases.win.json, assets.win.json, RELEASES) that the app's updater reads later (E19-S05);
      4. records the size (MFC-861): zip and unpacked size and a breakdown by native library, in
         artifacts/release/<version>/size-report.md and as a "Download size" section at the end of the release notes;
         it warns when the zip grew more than 10% over the last row of docs/release-sizes.md;
      5. creates the GitHub Release as a draft with the notes and those files, and publishes the draft only once every
         upload worked. It never overwrites a release: it stops if one (draft or not) already has the tag.
    It needs the .NET SDK, PowerShell 7, the vpk tool and an authenticated gh (GH_TOKEN in the workflow).

    A real release needs a clean working tree, HEAD on the tag, and that tag pushed to origin.
    -Draft and -DryRun skip those checks, so the whole flow can be tried before the tag exists.

.PARAMETER Tag
    The pushed tag to release, e.g. v1.6.0. The workflow passes the tag that triggered it.

.PARAMETER Version
    Overrides the version. Only with -Draft or -DryRun, and not with -Tag.

.PARAMETER Section
    The RELEASE-NOTES.md section to take the notes from. Defaults to the version ("Unreleased" for a 0.x test version).

.PARAMETER Draft
    Leaves the release a draft (visible only to people with write access), which can be published or deleted on GitHub.
    Without -Tag the tag is not created until the draft is published, so --target is the current commit, which must be
    pushed to origin.

.PARAMETER DryRun
    Builds and packs, then prints the gh commands instead of running them.

.PARAMETER SkipBuild
    Reuses the packages from an earlier run in artifacts/release/<version>. Not for a real release.

.EXAMPLE
    pwsh tools/publish-release/New-Release.ps1 -DryRun
    pwsh tools/publish-release/New-Release.ps1 -Draft -Version 0.0.1-trial
    pwsh tools/publish-release/New-Release.ps1 -Tag v1.6.0
#>
[CmdletBinding()]
param(
    [string] $Tag,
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
$fromTag = [bool] $Tag   # PowerShell names ignore case: $tag below is the same variable.
if ($fromTag) {
    if ($Version) { throw 'Give -Tag or -Version, not both.' }
    if ($Tag -notmatch '^v(?<version>.+)$') { throw "Tag '$Tag' doesn't start with v (v1.6.0, v1.6.0-beta.1)." }
    $Version = $Matches['version']
} elseif ($Version) {
    if (-not $trial) { throw 'Use -Version only with -Draft or -DryRun: a real release takes the version from its tag.' }
} else {
    $Version = $declared
}
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') {
    throw "'$Version' is not a SemVer version without build metadata (1.0.0, 1.1.0-rc.1)."
}
$tag = "v$Version"
$commit = (git rev-parse HEAD).Trim()
# A test tag (v0.0.1-ci-test.1, any major version 0) proves the workflow without making a release: it stays a draft (MFC-166).
$testRelease = $Version.StartsWith('0.', [StringComparison]::Ordinal)
$prerelease = $Version.Contains('-')
# Test releases get a channel of their own, so a test draft can never be the base of a real release's delta.
$channel = if ($testRelease) { 'test' } elseif ($prerelease) { 'beta' } else { 'win' }
$keepDraft = $Draft -or $testRelease
if (-not $testRelease -and ($Version -replace '-.*$', '') -ne $declared) {
    throw "The version $Version doesn't match <Version>$declared</Version> in Directory.Build.props. Bump it on the release branch first (docs/development-workflow.md)."
}

if (-not $trial) {
    if (git status --porcelain) { throw 'The working tree is not clean.' }
    $tagCommit = (git rev-parse --verify --quiet "refs/tags/$tag^{commit}")
    if (-not $tagCommit) { throw "Tag $tag doesn't exist. Tag the release first (docs/development-workflow.md)." }
    if ($tagCommit.Trim() -ne $commit) { throw "HEAD is not at tag $tag. Check out the tag." }
    $remote = git ls-remote --tags origin "refs/tags/$tag" "refs/tags/$tag^{}"
    if (-not $remote) { throw "Tag $tag isn't on origin. Push it first." }
    if (-not ($remote | Where-Object { $_ -like "$commit*" })) { throw "Tag $tag on origin points at a different commit than HEAD." }
}
if (-not $DryRun) {
    # Never overwrite or add to a release: a draft doesn't hold its tag, so gh would happily create a second one.
    $existing = gh release list --limit 1000 --json tagName,isDraft | ConvertFrom-Json | Where-Object tagName -EQ $tag
    if ($LASTEXITCODE -ne 0) { throw "gh release list failed with exit code $LASTEXITCODE." }
    if ($existing) {
        throw "A release$(if ($existing[0].isDraft) { ' (draft)' }) for $tag already exists. To build it again, delete it on GitHub first."
    }
}

# 2. Notes from RELEASE-NOTES.md (user-facing; MFC-1165). They go to the GitHub Release and the Velopack package.
if (-not $Section) {
    # A prerelease (1.6.0-beta.1) takes its own section if there is one, else Unreleased: its entries move to the
    # version only on the release branch.
    $Section = if ($testRelease) { 'Unreleased' } elseif ($prerelease -and -not (Select-String -Path RELEASE-NOTES.md -SimpleMatch "## $Version" -Quiet)) { 'Unreleased' } else { $Version }
}
$releaseNotes = Get-Content RELEASE-NOTES.md -Raw
$escaped = [regex]::Escape($Section)
$match = [regex]::Match($releaseNotes, "(?ms)^## $escaped(?: — [^\r\n]*)?\r?\n(?<body>.*?)(?=^## |\z)")
$notes = if ($match.Success) { $match.Groups['body'].Value.Trim() } else { '' }
if (-not $notes -and $testRelease -and $Section -eq 'Unreleased') {
    $notes = 'Test build.'   # Unreleased stays empty in development, so a test tag has nothing to show.
}
if (-not $match.Success -and -not $notes) { throw "RELEASE-NOTES.md has no '## $Section' section. Write it on the release branch (docs/development-workflow.md)." }
if (-not $notes) { throw "The '## $Section' section of RELEASE-NOTES.md is empty. Write the release notes on the release branch (docs/development-workflow.md)." }

$output = Join-Path 'artifacts' 'release' $Version
$publishDir = Join-Path $output 'publish'
$installerDir = Join-Path $output 'installer'
$zipName = "MediaFileClassifier-$Version-win-x64.zip"
$zip = Join-Path $output $zipName
$setupName = "MediaFileClassifier-$Version-win-x64-Setup.exe"
$setup = Join-Path $output $setupName
$chooseZipName = "MediaFileClassifier-$Version-win-x64-Setup-ChooseFolder.zip"
$chooseZip = Join-Path $output $chooseZipName
$launcherDir = Join-Path $output 'launcher'
$hashFile = Join-Path $output "MediaFileClassifier-$Version-win-x64.sha256"
$notesFile = Join-Path $output 'notes.md'
$licenseSource = Join-Path 'tools' 'publish-release' 'licenses'

# 3. Build and pack.
New-Item -ItemType Directory -Force $output | Out-Null
Set-Content -Path $notesFile -Value $notes -Encoding utf8
if (-not $SkipBuild) {
    Remove-Item $publishDir, $installerDir, $launcherDir, $zip, $setup, $chooseZip, $hashFile -Recurse -Force -ErrorAction SilentlyContinue
    # The build runs third-party MSBuild targets from NuGet packages: it doesn't get the release token.
    $token = $env:GH_TOKEN
    Remove-Item Env:GH_TOKEN -ErrorAction SilentlyContinue
    try {
        Invoke-Native dotnet @('publish', 'src/MediaFileClassifier.Desktop', '-p:PublishProfile=win-x64', "-p:Version=$Version", '-o', $publishDir, '-v', 'q')
        # The folder-picker launcher (MFC-1159, DNEW-1): a 20 KB .NET Framework 4.8 exe, shipped with Setup.exe in one zip.
        Invoke-Native dotnet @('publish', 'tools/MediaFileClassifier.InstallLauncher', '-c', 'Release', "-p:Version=$Version", '-o', $launcherDir, '-v', 'q')
    } finally {
        if ($token) { $env:GH_TOKEN = $token }
    }
    # Help > About and the first log line read the informational version (D508): it must be the tag's version plus
    # this commit, which the SDK appends (MFC-890).
    $productVersion = (Get-Item (Join-Path $publishDir 'MediaFileClassifier.Desktop.exe')).VersionInfo.ProductVersion
    if ($productVersion -ne "$Version+$commit") {
        throw "The published app's version is '$productVersion', not '$Version+$commit'."
    }
    foreach ($required in @('LICENSE', 'THIRD_PARTY_NOTICES.md', $licenseSource)) {
        if (-not (Test-Path $required)) { throw "$required is missing: the release zip must carry the licence texts." }
    }
    Copy-Item LICENSE, THIRD_PARTY_NOTICES.md -Destination $publishDir
    Copy-Item $licenseSource -Destination (Join-Path $publishDir 'licenses') -Recurse -Exclude 'README.md'
    # The delta is made against the latest release of the channel on GitHub, which "vpk download github" fetches
    # first (New-Installer.ps1 drops it when it isn't older, as for a hotfix of an older line). A test version such as
    # 0.0.1-trial is older than every release, so it gets no delta.
    $downloadPrevious = -not $testRelease
    & (Join-Path $PSScriptRoot 'New-Installer.ps1') -PublishDir $publishDir -Version $Version -OutputDir $installerDir -ReleaseNotes $notesFile -Channel $channel -Prerelease:$prerelease -DownloadPrevious:$downloadPrevious
    Copy-Item (Join-Path $installerDir "MediaFileClassifier.App-$channel-Portable.zip") $zip
    Copy-Item (Join-Path $installerDir "MediaFileClassifier.App-$channel-Setup.exe") $setup
    # Launcher and Setup.exe side by side: the launcher runs the one *-Setup.exe in its own folder.
    $chooseStage = Join-Path $launcherDir 'zip'
    New-Item -ItemType Directory -Force $chooseStage | Out-Null
    Copy-Item (Join-Path $launcherDir 'MediaFileClassifier-ChooseInstallFolder.exe') $chooseStage
    Copy-Item $setup $chooseStage
    Set-Content -Path (Join-Path $chooseStage 'README.txt') -Encoding utf8 -Value @(
        'Media File Classifier: install into a folder of your choice',
        '',
        'Unzip everything into one folder and run MediaFileClassifier-ChooseInstallFolder.exe. It asks for the folder, then runs',
        'the Setup.exe beside it. No administrator rights are needed; use a folder in your user folder or on another drive.',
        'Choose an empty or new folder: uninstalling deletes the whole install folder. Browse adds a MediaFileClassifier',
        'folder of its own. To install into the default folder instead, run the Setup.exe alone.')
    Compress-Archive -Path (Join-Path $chooseStage '*') -DestinationPath $chooseZip -CompressionLevel Optimal
}
foreach ($file in $zip, $setup, $chooseZip) {
    if (-not (Test-Path $file)) { throw "$file doesn't exist. Run without -SkipBuild." }
}
# This version's update packages and the feed, as "vpk upload github" would upload them. Not the previous release's
# full package, which only served as the delta's base.
$feed = @(Get-ChildItem $installerDir -File | Where-Object {
        # Velopack names a non-default channel's packages MediaFileClassifier.App-<version>-<channel>-full.nupkg.
        $_.Name -in "releases.$channel.json", "assets.$channel.json" -or $_.Name -like 'RELEASES*' -or
        $_.Name -match "^MediaFileClassifier\.App-$([regex]::Escape($Version))(-$channel)?-(full|delta)\.nupkg$"
    } | ForEach-Object FullName)
$size = Get-SizeReport $publishDir $zip $setup $Version
Set-Content -Path (Join-Path $output 'size-report.md') -Value $size.Text -Encoding utf8
Add-Content -Path $notesFile -Value ([Environment]::NewLine + [Environment]::NewLine + '### Requirements' + [Environment]::NewLine + [Environment]::NewLine + 'Windows 11 x64. No .NET install is needed. Run the Setup.exe: it installs for your Windows account only, without administrator rights, and starts the app. If the [Visual C++ Redistributable 2015-2022 (x64)](https://aka.ms/vs/17/release/vc_redist.x64.exe) that model analysis needs is missing, Setup installs it first, which asks for administrator approval once. To choose the install folder, download the Setup-ChooseFolder zip instead, unzip it and run the launcher in it (it holds the same Setup.exe). The portable zip runs from any folder and needs that runtime installed by hand. The build is not signed yet, so Windows SmartScreen may warn: choose More info, then Run anyway. Video analysis needs FFmpeg installed separately (docs/native-dependencies.md): run winget install --id Gyan.FFmpeg.Essentials, or unpack it into %LOCALAPPDATA%\MediaFileClassifier\ffmpeg (the setup wizard opens that folder), not into the install folder, which an update replaces.' + [Environment]::NewLine + [Environment]::NewLine + '### Download size' + [Environment]::NewLine + [Environment]::NewLine + $size.Text) -Encoding utf8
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
$sizeRow = '| {0} | {1:N1} | {2:N1} | <what changed> |' -f $Version, $size.ZipMb, $size.UnpackedMb
Write-Host "Add to docs/release-sizes.md: $sizeRow"
if ($env:GITHUB_STEP_SUMMARY) {
    Add-Content -Path $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Value (@("## Media File Classifier $Version", '', $size.Text, '', 'Row for docs/release-sizes.md:', '', '```', $sizeRow, '```', '') -join [Environment]::NewLine)
}
$hashLines = foreach ($file in $setup, $zip, $chooseZip) {
    $hash = (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
    '{0}: {1:N1} MB, sha256 {2}' -f (Split-Path $file -Leaf), ((Get-Item $file).Length / 1MB), $hash | Write-Host
    "$hash  $(Split-Path $file -Leaf)"
}
Set-Content -Path $hashFile -Value $hashLines -Encoding ascii

# 4. The release: a draft with every file first, published only once all uploads worked.
$ghArguments = @('release', 'create', $tag, $setup, $zip, $chooseZip, $hashFile) + $feed + @('--title', "Media File Classifier $Version", '--notes-file', $notesFile, '--draft')
if ($prerelease) { $ghArguments += '--prerelease' }
# A local -Draft trial runs before the tag exists: GitHub creates it when the draft is published.
if ($trial -and -not $fromTag) { $ghArguments += @('--target', $commit) } else { $ghArguments += '--verify-tag' }
$publishArguments = @('release', 'edit', $tag, '--draft=false')
if (-not $prerelease) {
    # A hotfix of an older line (1.5.1 after 1.6.0) must not become "Latest" (the front page and the download link point at
    # it). The updater doesn't depend on it: it reads the feeds of the newest releases and takes the highest version.
    $newer = @(gh release list --limit 1000 --exclude-drafts --exclude-pre-releases --json tagName | ConvertFrom-Json | Where-Object {
            $_.tagName -match '^v\d+\.\d+\.\d+$' -and [System.Management.Automation.SemanticVersion] $_.tagName.Substring(1) -gt [System.Management.Automation.SemanticVersion] $Version
        })
    if ($LASTEXITCODE -ne 0) { throw "gh release list failed with exit code $LASTEXITCODE." }
    $publishArguments += $(if ($newer) { '--latest=false' } else { '--latest' })
}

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
    if (-not $keepDraft) { Write-Host "Then: gh $($publishArguments -join ' ')" }
    return
}

Invoke-Native gh $ghArguments
if ($keepDraft) {
    Write-Host "`nCreated the draft release $tag. Publish or delete it on GitHub."
} else {
    Invoke-Native gh $publishArguments
    Write-Host "`nPublished release $tag."
}
if ($env:GITHUB_STEP_SUMMARY) {
    Add-Content -Path $env:GITHUB_STEP_SUMMARY -Encoding utf8 -Value "Release $tag$(if ($keepDraft) { ' (draft)' }) created with $($feed.Count + 4) files; Velopack channel ``$channel``."
}
