# Compares every scenario's observed outcome with eng/expected.json, writes a job summary table and fails on any mismatch.
# "observe" never passes: it marks a discovery run whose expectations are not decided yet.
param(
    [Parameter(Mandatory)][string]$Job,
    [string]$ExpectedFile = (Join-Path $PSScriptRoot 'expected.json'),
    [string]$ResultsRoot = (Join-Path $PSScriptRoot '..\results')
)
$ErrorActionPreference = 'Stop'

$expected = Get-Content $ExpectedFile -Raw | ConvertFrom-Json
$jobDefinition = $expected.jobs.$Job
if ($null -eq $jobDefinition) { throw "Unknown job '$Job'." }

function Read-Json($path) { if (Test-Path $path) { Get-Content $path -Raw | ConvertFrom-Json } else { $null } }

function Get-Outcome($directory, $scenario) {
    $maxReleaseMs = if ($null -ne $scenario.maxReleaseMs) { [int]$scenario.maxReleaseMs } else { 120 }
    $process = Read-Json (Join-Path $directory 'process.json')
    $result = Read-Json (Join-Path $directory 'result.json')
    $progressPath = Join-Path $directory 'progress.log'
    $progress = if (Test-Path $progressPath) { @(Get-Content $progressPath) } else { @() }

    if ($null -eq $process) { return @{ kind = 'missing'; detail = 'no process.json' } }

    # The last line comes from progress.log, which is plain text, not from process.json.
    $lastLine = if ($progress.Count -gt 0) { [string]$progress[-1] } else { '' }

    $isAccessViolation = ($process.exitCodeHex -eq '0xC0000005')
    if ($isAccessViolation) {
        $isMuxFault = ($process.faultingModule -eq 'Microsoft.UI.Xaml.dll') -and ($process.exceptionCode -eq 'c0000005' -or $process.exceptionCode -eq '0xc0000005')
        $diedInRound = ($lastLine -match '^round \d+ (window-closed|releasing|released|collected)')
        $releaseLines = $progress | Where-Object { $_ -match 'released \+(\d+) ms' } | ForEach-Object { [int]([regex]::Match($_, 'released \+(\d+) ms').Groups[1].Value) }
        $hasEarlyRelease = @($releaseLines | Where-Object { $_ -le $maxReleaseMs }).Count -gt 0
        $detail = "module=$($process.faultingModule) $($process.faultingModuleVersion) offset=$($process.faultOffset) last='$lastLine'"
        if ($isMuxFault -and $diedInRound -and $hasEarlyRelease) { return @{ kind = 'crash'; detail = $detail } }
        return @{ kind = 'other-crash'; detail = "$detail muxFault=$isMuxFault diedInRound=$diedInRound hasEarlyRelease=$hasEarlyRelease" }
    }

    if ($process.exitCode -eq 0 -and $null -ne $result -and $null -eq $result.error) {
        $detail = "rounds=$($result.roundsCompleted)/$($result.roundsRequested) collectedByEnd=$($result.collectedByEnd) collectedInRound=$($result.collectedInRound) textChangedSeen=$($result.textChangedSeenBeforeRelease) templateRootChanged=$($result.templateRootChanged)"
        return @{ kind = 'clean'; detail = $detail; result = $result }
    }

    return @{ kind = 'failed'; detail = "exit=$($process.exitCodeHex) timedOut=$($process.timedOut) error=$($result.error) last='$lastLine'" }
}

$rows = New-Object System.Collections.Generic.List[string]
$rows.Add('| Scenario | Expected | Observed (per process) | Verdict |')
$rows.Add('|---|---|---|---|')
$failures = 0

foreach ($scenario in $jobDefinition.scenarios) {
    $outcomes = @()
    for ($repeat = 1; $repeat -le $scenario.repeats; $repeat++) {
        $outcomes += , (Get-Outcome (Join-Path $ResultsRoot "$Job\$($scenario.name)\$repeat") $scenario)
    }

    $kinds = ($outcomes | ForEach-Object { $_.kind }) -join ', '
    $crashCount = @($outcomes | Where-Object { $_.kind -eq 'crash' }).Count
    $verdict = 'FAIL'
    $note = ''

    switch ($scenario.expect) {
        'crash' {
            $required = if ($null -ne $scenario.atLeast) { [int]$scenario.atLeast } else { [int]$scenario.repeats }
            if ($crashCount -ge $required) { $verdict = 'ok' } else { $note = "needs $required crash(es)" }
        }
        'clean' {
            $allClean = @($outcomes | Where-Object { $_.kind -ne 'clean' }).Count -eq 0
            $guardsHold = $true
            foreach ($outcome in $outcomes) {
                if ($outcome.kind -ne 'clean') { continue }
                $result = $outcome.result
                if ($result.roundsCompleted -ne $result.roundsRequested) { $guardsHold = $false }
                if ($result.collectedByEnd -lt (0.9 * $result.roundsRequested)) { $guardsHold = $false; $note = 'collection guard: fewer than 90% of controls were collected' }
                if ($scenario.requireTextChangedSeen -and $result.textChangedSeenBeforeRelease -ne $result.roundsRequested) { $guardsHold = $false; $note = 'TextChanged was not seen in every round' }
            }
            if ($allClean -and $guardsHold) { $verdict = 'ok' }
        }
        default {
            $note = "DISCOVERY: expectation not set; observed=$kinds"
        }
    }

    if ($verdict -ne 'ok') { $failures++ }
    $details = ($outcomes | ForEach-Object { "$($_.kind): $($_.detail)" }) -join '<br>'
    $rows.Add("| ``$($scenario.name)`` | $($scenario.expect) | $details | $verdict $note |")
}

$table = $rows -join "`n"
Write-Output $table
if ($env:GITHUB_STEP_SUMMARY) {
    Add-Content -Path $env:GITHUB_STEP_SUMMARY -Value "### $Job`n`n$table`n"
}

if ($failures -gt 0) {
    Write-Output "::error::$failures scenario(s) did not match eng/expected.json for job $Job."
    exit 1
}
