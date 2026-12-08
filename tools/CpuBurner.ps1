<#
.SYNOPSIS
    Keeps the CPU busy at a chosen load, to expose tests that only pass on an idle machine (MFC-1125, D748).

.DESCRIPTION
    Dot-source this file, then call Start-CpuBurner and, when the work is done, Stop-CpuBurner:

        . tools/CpuBurner.ps1
        Start-CpuBurner -Load 50
        try { dotnet test } finally { Stop-CpuBurner }

    Start-CpuBurner starts one process per logical core. Each one spins for Load percent of every 100 ms and sleeps for the
    rest, so the machine sits at about Load percent in total. A burner ends by itself when the process that started it ends
    or after -MaxSeconds, so a crashed run does not leave it spinning.
#>

$script:MfcBurners = @()

function Start-CpuBurner {
    [CmdletBinding()]
    param(
        # Target CPU load of the whole machine, 1-100.
        [ValidateRange(1, 100)][int] $Load = 50,
        # Safety net: a burner stops after this long even if nobody stops it.
        [int] $MaxSeconds = 3600,
        # Number of burner processes; the default is one per logical core.
        [int] $Processes = [Environment]::ProcessorCount
    )

    Stop-CpuBurner
    $hostPath = (Get-Process -Id $PID).Path
    $worker = {
        param($parentId, $load, $maxSeconds)
        $busyMs = [int]($load)
        $sleepMs = 100 - $busyMs
        $clock = [Diagnostics.Stopwatch]::StartNew()
        while ($clock.Elapsed.TotalSeconds -lt $maxSeconds) {
            if (-not (Get-Process -Id $parentId -ErrorAction SilentlyContinue)) { break }
            $slice = [Diagnostics.Stopwatch]::StartNew()
            while ($slice.ElapsedMilliseconds -lt $busyMs) { }
            if ($sleepMs -gt 0) { Start-Sleep -Milliseconds $sleepMs }
        }
    }
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes("& { $worker } $PID $Load $MaxSeconds"))
    $script:MfcBurners = @(1..$Processes | ForEach-Object {
        Start-Process -FilePath $hostPath -ArgumentList @('-NoProfile', '-NonInteractive', '-EncodedCommand', $encoded) -WindowStyle Hidden -PassThru
    })
    Write-Host "CPU burner: $Processes processes at $Load % duty (stops with its parent, or after $MaxSeconds s)."
}

function Stop-CpuBurner {
    foreach ($burner in $script:MfcBurners) {
        try { if (-not $burner.HasExited) { $burner.Kill() } } catch { }
    }
    $script:MfcBurners = @()
}
