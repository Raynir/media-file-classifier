<#
.SYNOPSIS
    Runs tests many times, several at once, while the CPU is busy, and reports how many runs passed (MFC-1125, D749).

.DESCRIPTION
    "Passes N runs under load" in the Done-when line of a flaky-test bug means this script. It builds once, starts a CPU
    burner (tools/CpuBurner.ps1), then runs `dotnet test --no-build` -Runs times, -Parallel at a time, each run with its own
    results folder and log. It prints pass and fail counts and the failed tests, and exits 1 if any run failed.

    Pick what to run with -Project (short name such as Infrastructure.Tests, or a path), and narrow it with -Class,
    -Method or -Filter. With no -Project it runs the whole default suite (a solution run, Large tests left out).

    The script honours the full-run lock: only one full or stress run at a time on this machine (-LockFile, default
    $env:MFC_FULL_RUN_LOCK, else mfc-notes\testing\full-run.lock when that folder exists; none on CI). A lock younger than
    20 minutes makes it wait, polling every minute for at most 30 minutes.

.EXAMPLE
    tools/Test-Stress.ps1 -Project Infrastructure.Tests -Class '*JobRetentionTests' -Runs 20 -Parallel 4

.EXAMPLE
    tools/Test-Stress.ps1 -Project Ui.Tests -Method '*Menu_Opens*' -Runs 10 -Load 70

.EXAMPLE
    tools/Test-Stress.ps1 -Runs 3 -Parallel 1          # the nightly run: the whole default suite 3 times in a row
#>
[CmdletBinding()]
param(
    [string] $Project,
    [string] $Class,
    [string] $Method,
    # Extra --filter-* options for the test host, as one string, e.g. '--filter-trait "Size=Large"'.
    [string] $Filter,
    [int] $Runs = 10,
    # How many runs go at the same time. The default is 2 for one test class or method, and 1 for a project or the suite.
    [int] $Parallel,
    # CPU burner load of the whole machine in percent; 0 switches the burner off.
    [ValidateRange(0, 100)][int] $Load = 50,
    [string] $Configuration = 'Debug',
    [switch] $NoBuild,
    [string] $LockFile,
    [string] $Owner = "Test-Stress.ps1 $env:USERNAME",
    # Where the per-run results and logs go; default: a new folder under artifacts/stress.
    [string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'CpuBurner.ps1')

if (-not $Parallel) { $Parallel = if ($Class -or $Method -or $Filter) { 2 } else { 1 } }
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repoRoot ('artifacts/stress/' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null

# ---- the full-run lock -------------------------------------------------------------------------------------------------
if (-not $LockFile) {
    $LockFile = $env:MFC_FULL_RUN_LOCK
    if (-not $LockFile) {
        $notes = 'D:\Development\GitHub\mfc-notes\testing'
        if (Test-Path -LiteralPath $notes) { $LockFile = Join-Path $notes 'full-run.lock' }
    }
}
$lockHeld = $false
function Enter-FullRunLock {
    if (-not $LockFile) { return }
    $waited = 0
    while ((Test-Path -LiteralPath $LockFile) -and ((Get-Date) - (Get-Item -LiteralPath $LockFile).LastWriteTime).TotalMinutes -lt 20) {
        if ($waited -ge 30) { throw "The full-run lock $LockFile is still held after 30 minutes: $(Get-Content -LiteralPath $LockFile -Raw -ErrorAction SilentlyContinue). Ask the user." }
        Write-Host "Waiting for the full-run lock ($LockFile): $(Get-Content -LiteralPath $LockFile -Raw -ErrorAction SilentlyContinue)"
        Start-Sleep -Seconds 60
        $waited++
    }
    Set-Content -LiteralPath $LockFile -Value "$Owner $(Get-Date -Format 'yyyy-MM-dd HH:mm')"
    $script:lockHeld = $true
}
function Exit-FullRunLock {
    if ($script:lockHeld -and (Test-Path -LiteralPath $LockFile)) { Remove-Item -LiteralPath $LockFile -Force }
    $script:lockHeld = $false
}

# ---- what to run -------------------------------------------------------------------------------------------------------
$targetArgs = @()
if ($Project) {
    $path = if (Test-Path -LiteralPath $Project) { $Project } else { Join-Path $repoRoot "tests/MediaFileClassifier.$($Project -replace '^MediaFileClassifier\.', '')" }
    if (-not (Test-Path -LiteralPath $path)) { throw "No test project at '$path'." }
    $targetArgs += @('--project', "`"$path`"")
}
$hostArgs = @()
if ($Class) { $hostArgs += @('--filter-class', $Class) }
if ($Method) { $hostArgs += @('--filter-method', $Method) }
$hostArgsText = ($hostArgs | ForEach-Object { if ($_ -match '\s') { "`"$_`"" } else { $_ } }) -join ' '
if ($Filter) { $hostArgsText = "$hostArgsText $Filter".Trim() }

Enter-FullRunLock
try {
    if (-not $NoBuild) {
        Write-Host "Building ($Configuration)..."
        Push-Location $repoRoot
        try { & dotnet build --configuration $Configuration -v q --nologo | Select-Object -Last 5 | Write-Host }
        finally { Pop-Location }
        if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }
    }
    if ($Load -gt 0) { Start-CpuBurner -Load $Load }

    Write-Host "Running $Runs run(s), $Parallel at a time. Output: $OutputDirectory"
    $started = Get-Date
    $running = @{}
    $results = [Collections.Generic.List[object]]::new()
    $next = 1
    while ($next -le $Runs -or $running.Count -gt 0) {
        while ($next -le $Runs -and $running.Count -lt $Parallel) {
            $runDir = Join-Path $OutputDirectory ('run{0:D3}' -f $next)
            New-Item -ItemType Directory -Force -Path $runDir | Out-Null
            $argumentList = @('test') + $targetArgs + @('--no-build', '--configuration', $Configuration, '--results-directory', "`"$runDir`"", '--report-xunit-trx')
            if ($hostArgsText) { $argumentList += $hostArgsText }
            $process = Start-Process -FilePath 'dotnet' -ArgumentList $argumentList -WorkingDirectory $repoRoot -PassThru -NoNewWindow `
                -RedirectStandardOutput (Join-Path $runDir 'output.log') -RedirectStandardError (Join-Path $runDir 'error.log')
            $running[$next] = $process
            $next++
        }
        Start-Sleep -Seconds 2
        if ($lockHeld -and $LockFile -and (Test-Path -LiteralPath $LockFile)) { (Get-Item -LiteralPath $LockFile).LastWriteTime = Get-Date }
        foreach ($index in @($running.Keys)) {
            $process = $running[$index]
            if ($process.HasExited) {
                $results.Add([pscustomobject] @{ Run = $index; ExitCode = $process.ExitCode })
                $running.Remove($index)
                $label = if ($process.ExitCode -eq 0) { 'passed' } else { "FAILED (exit code $($process.ExitCode))" }
                Write-Host ('run {0}/{1}: {2}' -f $results.Count, $Runs, $label)
            }
        }
    }
}
finally {
    Stop-CpuBurner
    Exit-FullRunLock
}

# ---- report ------------------------------------------------------------------------------------------------------------
$failed = @($results | Where-Object ExitCode -NE 0 | Sort-Object Run)
$passed = $results.Count - $failed.Count
Write-Host ''
Write-Host ('Stress result: {0} of {1} runs passed, {2} failed, in {3:N1} min (load {4} %, {5} at a time).' -f $passed, $results.Count, $failed.Count, ((Get-Date) - $started).TotalMinutes, $Load, $Parallel)
if ($failed.Count -gt 0) {
    $failedTests = foreach ($run in $failed) {
        $log = Join-Path $OutputDirectory ('run{0:D3}/output.log' -f $run.Run)
        if (Test-Path -LiteralPath $log) { Select-String -LiteralPath $log -Pattern '^\s*failed ' | ForEach-Object { $_.Line.Trim() } }
    }
    $failedTests | Group-Object | Sort-Object Count -Descending | ForEach-Object { Write-Host ('  {0}x {1}' -f $_.Count, $_.Name) }
    Write-Host ('Failed runs: ' + (($failed | ForEach-Object Run) -join ', ') + ". Logs: $OutputDirectory")
    exit 1
}
