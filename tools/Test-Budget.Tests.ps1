<#
.SYNOPSIS
    Checks what fails tools/Test-Budget.ps1 -Enforce, on made-up TRX files (MFC-1217).

.DESCRIPTION
    Each case builds the TRX files of one run in a temp folder, runs the check over them and compares whether it failed.
    Run it after a change to tools/Test-Budget.ps1. It prints one line per case and exits 1 if any case is wrong.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$script = Join-Path $PSScriptRoot 'Test-Budget.ps1'
$origin = [datetimeoffset] '2026-01-01T00:00:00+00:00'

# One test: it starts $Start seconds into the run and takes $Seconds.
function New-Test([string] $Project, [string] $Name, [double] $Start, [double] $Seconds) {
    [pscustomobject] @{ Project = $Project; Name = "$Project.$Name"; Start = $Start; Seconds = $Seconds }
}

# $Lanes xunit threads of one project that finish a test of $Seconds, one after another, from $From to $To.
function New-Lanes([string] $Project, [double] $From, [double] $To, [int] $Lanes = 1, [double] $Seconds = 1) {
    foreach ($lane in 1..$Lanes) {
        for ($start = $From + ($lane - 1) * 0.1; $start + $Seconds -le $To; $start += $Seconds) {
            New-Test $Project "Quick_${lane}_$start" $start $Seconds
        }
    }
}

function Write-Trx([string] $Directory, [object[]] $Tests) {
    foreach ($group in $Tests | Group-Object Project) {
        $results = foreach ($test in $group.Group) {
            $from = $origin.AddSeconds($test.Start)
            '<UnitTestResult testName="{0}" duration="{1}" startTime="{2:o}" endTime="{3:o}" />' -f
                $test.Name, [TimeSpan]::FromSeconds($test.Seconds).ToString('c'), $from, $from.AddSeconds($test.Seconds)
        }
        $finish = ($group.Group | ForEach-Object { $_.Start + $_.Seconds } | Measure-Object -Maximum).Maximum
        $xml = @(
            '<?xml version="1.0" encoding="utf-8"?>'
            '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">'
            '<Times start="{0:o}" finish="{1:o}" />' -f $origin, $origin.AddSeconds($finish)
            '<Results>'
            $results
            '</Results>'
            '<TestDefinitions><UnitTest storage="{0}.dll" /></TestDefinitions>' -f $group.Name
            '</TestRun>'
        )
        Set-Content -LiteralPath (Join-Path $Directory "$($group.Name).trx") -Value $xml
    }
}

$cases = @(
    @{
        Case  = 'a slow test alone, after the other projects finished'
        Fails = $true
        Tests = @(New-Lanes 'Ui' 0 20) + @(New-Test 'Infrastructure' 'Slow' 20 40)
    }
    @{
        Case  = 'a slow test next to normal tests'
        Fails = $true
        Tests = @(New-Lanes 'Infrastructure' 0 60 3) + @(New-Test 'Infrastructure' 'Slow' 5 40)
    }
    @{
        Case  = 'a slow test next to one other slow test, nothing else running'
        Fails = $true
        Tests = @(New-Test 'Infrastructure' 'Slow' 0 40) + @(New-Test 'Infrastructure' 'AlsoSlow' 1 45)
    }
    @{
        Case  = 'several slow tests next to normal tests'
        Fails = $true
        Tests = @(New-Lanes 'Ui' 0 60 2) + @(1..4 | ForEach-Object { New-Test 'Infrastructure' "Slow$_" $_ 40 })
    }
    @{
        Case  = 'a test over the line also outside the pause'
        Fails = $true
        Tests = @(New-Lanes 'Infrastructure' 0 30) + @(New-Lanes 'Infrastructure' 42 60) +
            @(1..3 | ForEach-Object { New-Test 'Infrastructure' "Slow$_" 2 48 })
    }
    @{
        Case  = 'a test over the line after a pause shorter than 10 s'
        Fails = $true
        Tests = @(New-Lanes 'Infrastructure' 0 20 3) + @(New-Lanes 'Infrastructure' 29 60 3) +
            @(New-Test 'Infrastructure' 'Slow' 5 36)
    }
    @{
        Case  = 'a test over the 60 s cap during a pause'
        Fails = $true
        Tests = @(New-Lanes 'Infrastructure' 0 20 4) + @(New-Lanes 'Infrastructure' 60 70 4) +
            @(1..4 | ForEach-Object { New-Test 'Infrastructure' "Stuck$_" 10 61 })
    }
    @{
        Case  = 'one test over the line in a 14 s pause, in one project'
        Fails = $false
        Tests = @(New-Lanes 'Infrastructure' 0 20 4) + @(New-Lanes 'Infrastructure' 35 50 4) +
            @(New-Test 'Infrastructure' 'Paused' 5 35) + @(1..3 | ForEach-Object { New-Test 'Infrastructure' "Other$_" 19 17 })
    }
    @{
        Case  = 'one test over the line across two pauses, in two projects'
        Fails = $false
        Tests = @(New-Lanes 'Infrastructure' 0 10 3) + @(New-Lanes 'Infrastructure' 33 36 3) + @(New-Lanes 'Infrastructure' 49 55 3) +
            @(New-Test 'Infrastructure' 'Paused' 1 49) + @(New-Test 'Ui' 'Other' 9 26) + @(New-Test 'Ui' 'Another' 9 42) +
            @(New-Test 'Infrastructure' 'Third' 9 26) + @(New-Test 'Infrastructure' 'Fourth' 34 16)
    }
    @{
        Case  = 'a runner stall of MFC-1179: three tests over the line in two projects'
        Fails = $false
        Tests = @(New-Lanes 'Infrastructure' 0 80) + @(New-Test 'Infrastructure' 'A' 5 70) +
            @(New-Test 'Infrastructure' 'B' 6 65) + @(New-Test 'Ui' 'C' 7 62)
    }
    @{
        # The known limit of the pause rule: tests that are slow by themselves and fill every busy thread look like a pause.
        Case  = 'known limit: three slow tests at once with nothing else running'
        Fails = $false
        Tests = @(New-Lanes 'Ui' 0 5) + @(1..3 | ForEach-Object { New-Test 'Infrastructure' "Slow$_" 0 40 })
    }
)

$root = Join-Path ([IO.Path]::GetTempPath()) "test-budget-$([Guid]::NewGuid().ToString('N'))"
$githubActions, $githubSummary = $env:GITHUB_ACTIONS, $env:GITHUB_STEP_SUMMARY
$env:GITHUB_ACTIONS = $env:GITHUB_STEP_SUMMARY = $null
$wrong = 0
try {
    $number = 0
    foreach ($case in $cases) {
        $directory = New-Item -ItemType Directory -Path (Join-Path $root (++$number))
        Write-Trx $directory.FullName $case.Tests
        $global:LASTEXITCODE = 0
        & $script -ResultsDirectory $directory.FullName -AllowlistPath (Join-Path $root 'no-allowlist.txt') -Enforce 6> $null
        $failed = $LASTEXITCODE -ne 0
        if ($failed -ne $case.Fails) { $wrong++ }
        Write-Host ('{0}  {1}: {2}' -f $(if ($failed -eq $case.Fails) { 'ok   ' } else { 'WRONG' }), $(if ($failed) { 'fails ' } else { 'passes' }), $case.Case)
    }
}
finally {
    $env:GITHUB_ACTIONS, $env:GITHUB_STEP_SUMMARY = $githubActions, $githubSummary
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
if ($wrong -gt 0) { Write-Host "$wrong case(s) wrong"; exit 1 }
exit 0
