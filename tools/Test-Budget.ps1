<#
.SYNOPSIS
    Checks the test durations in xunit TRX files against the budgets of D744 (MFC-1125, D747).

.DESCRIPTION
    Reads every *.trx under -ResultsDirectory (one per test project) and checks:
      * a default-run test takes at most -TestBudgetSeconds (5 s), unless it is in the allowlist;
      * a project's wall time stays within its budget (Infrastructure 3.5 min, Ui 2.5 min, every other project 30 s);
      * an allowlist entry still names a test that is slow (the allowlist may only shrink).
    It writes a per-project duration summary (Markdown) and, on GitHub Actions, adds it to the job summary.

    A test's time is its wall time inside a run where every test project runs at once, so it swings with the machine's
    load: of the tests over 5 s in a run, most are over in that run only. So with -Enforce (CI, MFC-1132) only a test
    that takes more than -FailSeconds (30 s) and is not in the allowlist fails
    the run (exit 1). A test between 5 s and 30 s, a project over its wall budget and a stale allowlist entry are
    warnings. Without -Enforce nothing fails.

    A runner stall is not a slow test (MFC-1179): when the runner pauses, every test running at the time takes as long as
    the pause, in every project. So a test over -FailSeconds does not fail the run when, counting itself, at least
    -StallTests tests from at least two projects, none in the allowlist, were over -FailSeconds and running at the same moment. It is a warning instead, and
    the summary lists the stall.

    A shorter pause (MFC-1217) gives no 3 tests over the line, so it is seen another way: a stretch of at least
    -PauseSeconds (10 s) in which no test finished in any project while at least -PauseTests (3) tests ran right through
    it. That time is taken off each test that ran then, and a test over -FailSeconds does not fail the run when the rest
    of its time is within it. A test over -PauseCapSeconds (60 s) is never excused this way, since tests that hang every
    thread look like a pause too. It is a warning instead, and the summary lists the pauses.

    -WriteAllowlist rewrites the allowlist from the TRX files: every test over the budget, one name per line.

    Allowlist format (tools/test-budget-allowlist.txt): one full test name per line as in the TRX, '#' starts a comment,
    and a trailing '*' matches a prefix (for a parameterised test: the name up to the '(').
#>
[CmdletBinding()]
param(
    [string] $ResultsDirectory = 'TestResults',
    [string] $AllowlistPath = (Join-Path $PSScriptRoot 'test-budget-allowlist.txt'),
    [string] $SummaryPath,
    [double] $TestBudgetSeconds = 5,
    [double] $FailSeconds = 30,
    [int] $StallTests = 3,
    [double] $PauseSeconds = 10,
    [int] $PauseTests = 3,
    [double] $PauseCapSeconds = 60,
    [switch] $Enforce,
    [switch] $WriteAllowlist
)

$ErrorActionPreference = 'Stop'

# Wall budget per project in seconds; a project not listed gets the default.
$projectBudgets = @{
    'MediaFileClassifier.Infrastructure.Tests' = 210
    'MediaFileClassifier.Ui.Tests'             = 150
}
$defaultProjectBudget = 30

if (-not $SummaryPath) { $SummaryPath = Join-Path $ResultsDirectory 'test-durations.md' }

$files = @(Get-ChildItem -Path $ResultsDirectory -Filter '*.trx' -Recurse -File)
if ($files.Count -eq 0) { throw "No .trx files under '$ResultsDirectory'. Run dotnet test with --report-xunit-trx first." }

$projects = foreach ($file in $files) {
    [xml] $trx = Get-Content -LiteralPath $file.FullName -Raw
    $ns = [Xml.XmlNamespaceManager]::new($trx.NameTable)
    $ns.AddNamespace('t', 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010')
    $storage = $trx.SelectSingleNode('//t:UnitTest[@storage]', $ns)
    $name = if ($storage) { [IO.Path]::GetFileNameWithoutExtension($storage.GetAttribute('storage')) } else { $file.BaseName }
    $times = $trx.SelectSingleNode('/t:TestRun/t:Times', $ns)
    $wall = ([datetimeoffset] $times.GetAttribute('finish') - [datetimeoffset] $times.GetAttribute('start')).TotalSeconds
    $tests = @($trx.SelectNodes('//t:UnitTestResult[@duration]', $ns) | ForEach-Object {
        $start = $_.GetAttribute('startTime')
        $end = $_.GetAttribute('endTime')
        [pscustomobject] @{
            Name    = $_.GetAttribute('testName')
            Seconds = [TimeSpan]::Parse($_.GetAttribute('duration')).TotalSeconds
            Project = $name
            Start   = if ($start) { [datetimeoffset] $start } else { $null }
            End     = if ($end) { [datetimeoffset] $end } else { $null }
        }
    })
    [pscustomobject] @{
        Name   = $name
        Wall   = $wall
        Budget = if ($projectBudgets.ContainsKey($name)) { $projectBudgets[$name] } else { $defaultProjectBudget }
        Tests  = $tests
    }
}
$projects = @($projects | Sort-Object Name)

if ($WriteAllowlist) {
    $slow = $projects.Tests | Where-Object { $_.Seconds -gt $TestBudgetSeconds } | ForEach-Object { $_.Name } | Sort-Object -Unique
    $header = @(
        "# Default-run tests allowed to take more than $TestBudgetSeconds s (D744). Tools/Test-Budget.ps1 reads it.",
        '# The list may only shrink: fix a test, then delete its line. One full test name per line; a trailing * matches a prefix.'
    )
    Set-Content -LiteralPath $AllowlistPath -Value ($header + $slow)
    Write-Host "Wrote $($slow.Count) names to $AllowlistPath"
    return
}

$allowed = @()
if (Test-Path -LiteralPath $AllowlistPath) {
    $allowed = @(Get-Content -LiteralPath $AllowlistPath | ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith('#') })
}
function Test-Allowed([string] $testName) {
    foreach ($entry in $allowed) {
        if ($entry.EndsWith('*')) { if ($testName.StartsWith($entry.TrimEnd('*'), [StringComparison]::Ordinal)) { return $true } }
        elseif ($testName -ceq $entry) { return $true }
    }
    return $false
}

$longTests = @($projects.Tests | Where-Object { $_.Seconds -gt $FailSeconds -and $_.Start -and $_.End -and -not (Test-Allowed $_.Name) })
# The tests over the fail line that were running at one moment together with $test, itself included, when they make a
# runner stall: at least $StallTests of them, from at least two projects. Otherwise nothing. Only tests that are not in
# the allowlist count, so a test that is always slow is no evidence, and they must all run at once, not one after another
# inside $test's time.
function Get-Stall($test) {
    if (-not ($test.Start -and $test.End)) { return @() }
    $best = @()
    foreach ($moment in @($longTests | Where-Object { $_.Start -ge $test.Start -and $_.Start -lt $test.End } | ForEach-Object { $_.Start }) + $test.Start) {
        $running = @($longTests | Where-Object { $_.Start -le $moment -and $moment -lt $_.End })
        if ($running.Count -gt $best.Count) { $best = $running }
    }
    $projectCount = @($best | ForEach-Object { $_.Project } | Sort-Object -Unique).Count
    if ($best.Count -ge $StallTests -and $projectCount -ge 2) { return $best }
    return @()
}

# The runner pauses (MFC-1217): the stretches of at least $PauseSeconds between two test ends, across every project, that
# at least $PauseTests tests ran right through. With fewer, a test that is slow by itself would make its own pause. The
# half second allows for the tests that ended or started as the pause did.
$timed = @($projects.Tests | Where-Object { $_.Start -and $_.End })
$ends = @($timed | ForEach-Object { $_.End } | Sort-Object)
$pauses = @(for ($i = 1; $i -lt $ends.Count; $i++) {
    $from = $ends[$i - 1]
    $to = $ends[$i]
    if (($to - $from).TotalSeconds -lt $PauseSeconds) { continue }
    $latestStart = $from.AddSeconds(0.5)
    $earliestEnd = $to.AddSeconds(-0.5)
    $running = @($timed | Where-Object { $_.Start -le $latestStart -and $_.End -ge $earliestEnd }).Count
    if ($running -ge $PauseTests) {
        [pscustomobject] @{ Start = $from; End = $to; Seconds = ($to - $from).TotalSeconds; Running = $running }
    }
})
# How much of $test's time passed in runner pauses.
function Get-PausedSeconds($test) {
    $paused = 0.0
    if (-not ($test.Start -and $test.End)) { return $paused }
    foreach ($pause in $pauses) {
        $from = if ($pause.Start -gt $test.Start) { $pause.Start } else { $test.Start }
        $to = if ($pause.End -lt $test.End) { $pause.End } else { $test.End }
        if ($to -gt $from) { $paused += ($to - $from).TotalSeconds }
    }
    return $paused
}

$violations = [Collections.Generic.List[string]]::new()
$pausedTests = 0
$stalled = [Collections.Generic.List[object]]::new()
$failures = [Collections.Generic.List[string]]::new()
$report = [Text.StringBuilder]::new()
[void] $report.AppendLine('## Test durations')
[void] $report.AppendLine()
[void] $report.AppendLine('| Project | Tests | Wall time | Budget | Slowest test | Over 5 s | Result |')
[void] $report.AppendLine('|---|---:|---:|---:|---:|---:|---|')

$overBudgetTests = [Collections.Generic.List[object]]::new()
$seenSlow = [Collections.Generic.HashSet[string]]::new()
foreach ($project in $projects) {
    $slow = @($project.Tests | Where-Object { $_.Seconds -gt $TestBudgetSeconds })
    foreach ($test in $slow) { [void] $seenSlow.Add($test.Name) }
    $unlisted = @($slow | Where-Object { -not (Test-Allowed $_.Name) })
    foreach ($test in $unlisted) {
        $overBudgetTests.Add([pscustomobject] @{ Project = $project.Name; Name = $test.Name; Seconds = $test.Seconds })
        $message = '{0}: {1} took {2:N1} s (budget {3:N0} s, not in the allowlist)' -f $project.Name, $test.Name, $test.Seconds, $TestBudgetSeconds
        $stall = if ($test.Seconds -gt $FailSeconds) { @(Get-Stall $test) } else { @() }
        $paused = 0.0
        if ($test.Seconds -gt $FailSeconds -and $test.Seconds -le $PauseCapSeconds -and $stall.Count -eq 0) {
            $paused = Get-PausedSeconds $test
        }
        $excusedByPause = $paused -gt 0 -and $test.Seconds - $paused -le $FailSeconds
        if ($excusedByPause) {
            $pausedTests++
            $message += (', {0:N1} s of it in a runner pause, so it does not fail the run' -f $paused)
        }
        if ($stall.Count -gt 0) {
            $message += (' during a runner stall ({0} tests over {1:N0} s at once), so it does not fail the run' -f $stall.Count, $FailSeconds)
            foreach ($other in $stall) { if (-not $stalled.Contains($other)) { $stalled.Add($other) } }
        }
        $violations.Add($message)
        if ($test.Seconds -gt $FailSeconds -and $stall.Count -eq 0 -and -not $excusedByPause) { $failures.Add($message) }
    }
    $wallOver = $project.Wall -gt $project.Budget
    if ($wallOver) {
        $violations.Add(('{0}: wall time {1:N0} s is over its budget of {2:N0} s' -f $project.Name, $project.Wall, $project.Budget))
    }
    $slowest = ($project.Tests | Measure-Object -Property Seconds -Maximum).Maximum
    $result = if ($wallOver -or $unlisted.Count -gt 0) { 'over budget' } else { 'ok' }
    [void] $report.AppendLine(('| {0} | {1} | {2:N0} s | {3:N0} s | {4:N1} s | {5} | {6} |' -f $project.Name, $project.Tests.Count, $project.Wall, $project.Budget, $slowest, $slow.Count, $result))
}

# The allowlist may only shrink: an entry that no longer names a slow test must go.
# Only an entry whose tests ran in this run and are all well under the budget (below half of it) counts as stale, so a filtered run
# or a test at 4.9 s on a fast machine does not flag it.
function Test-Matches([string] $entry, [string] $testName) {
    if ($entry.EndsWith('*')) { return $testName.StartsWith($entry.TrimEnd('*'), [StringComparison]::Ordinal) }
    return $testName -ceq $entry
}
$stale = @($allowed | Where-Object {
    $entry = $_
    $matching = @($projects.Tests | Where-Object { Test-Matches $entry $_.Name })
    $matching.Count -gt 0 -and -not ($matching | Where-Object { $_.Seconds -ge $TestBudgetSeconds / 2 })
})
foreach ($entry in $stale) { $violations.Add("allowlist entry is not slow any more, delete it: $entry") }

if ($overBudgetTests.Count -gt 0) {
    [void] $report.AppendLine()
    [void] $report.AppendLine("### Tests over $TestBudgetSeconds s that are not in the allowlist")
    [void] $report.AppendLine()
    [void] $report.AppendLine('| Seconds | Test | Project |')
    [void] $report.AppendLine('|---:|---|---|')
    foreach ($test in ($overBudgetTests | Sort-Object Seconds -Descending)) {
        [void] $report.AppendLine(('| {0:N1} | `{1}` | {2} |' -f $test.Seconds, $test.Name, $test.Project))
    }
}
if ($stalled.Count -gt 0) {
    [void] $report.AppendLine()
    [void] $report.AppendLine("### Runner stalls: tests over $FailSeconds s at the same time in several projects (not failed)")
    [void] $report.AppendLine()
    [void] $report.AppendLine('| Seconds | Started | Test | Project |')
    [void] $report.AppendLine('|---:|---|---|---|')
    foreach ($test in ($stalled | Sort-Object Start)) {
        [void] $report.AppendLine(('| {0:N1} | {1:HH:mm:ss} | `{2}` | {3} |' -f $test.Seconds, $test.Start, $test.Name, $test.Project))
    }
}
if ($pausedTests -gt 0) {
    [void] $report.AppendLine()
    [void] $report.AppendLine('### Runner pauses: no test finished in any project')
    [void] $report.AppendLine()
    [void] $report.AppendLine('| Seconds | Started | Tests running through it |')
    [void] $report.AppendLine('|---:|---|---:|')
    foreach ($pause in $pauses) {
        [void] $report.AppendLine(('| {0:N1} | {1:HH:mm:ss} | {2} |' -f $pause.Seconds, $pause.Start, $pause.Running))
    }
}
if ($stale.Count -gt 0) {
    [void] $report.AppendLine()
    [void] $report.AppendLine('### Allowlist entries that are not slow any more (delete them)')
    [void] $report.AppendLine()
    foreach ($entry in $stale) { [void] $report.AppendLine("- ``$entry``") }
}
[void] $report.AppendLine()
$mode = if ($Enforce) { 'enforced' } else { 'report-only' }
[void] $report.AppendLine("Mode: $mode (fails over $FailSeconds s). $($violations.Count) warning(s), $($failures.Count) failure(s); the allowlist has $($allowed.Count) entries.")

$text = $report.ToString()
Set-Content -LiteralPath $SummaryPath -Value $text
if ($env:GITHUB_STEP_SUMMARY) { Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value $text }
Write-Host $text

foreach ($violation in $violations) {
    if ($env:GITHUB_ACTIONS) {
        $level = if ($Enforce -and $failures.Contains($violation)) { 'error' } else { 'warning' }
        Write-Host "::$level title=Test budget::$violation"
    }
    else { Write-Host "BUDGET: $violation" }
}
if ($failures.Count -gt 0 -and $Enforce) { exit 1 }
