# Runs every scenario of one job (see eng/expected.json), each in its own process, with its repeats.
param(
    [Parameter(Mandatory)][string]$Job,
    [string]$ExpectedFile = (Join-Path $PSScriptRoot 'expected.json'),
    [string]$AppDirectory = (Join-Path $PSScriptRoot '..\artifacts\app'),
    [string]$ResultsRoot = (Join-Path $PSScriptRoot '..\results')
)
$ErrorActionPreference = 'Stop'

$expected = Get-Content $ExpectedFile -Raw | ConvertFrom-Json
$jobDefinition = $expected.jobs.$Job
if ($null -eq $jobDefinition) { throw "Unknown job '$Job'." }

$exe = Join-Path $AppDirectory "$($jobDefinition.app).exe"
if (-not (Test-Path $exe)) { throw "$exe was not built." }

foreach ($scenario in $jobDefinition.scenarios) {
    for ($repeat = 1; $repeat -le $scenario.repeats; $repeat++) {
        $directory = Join-Path $ResultsRoot "$Job\$($scenario.name)\$repeat"
        & (Join-Path $PSScriptRoot 'run-scenario.ps1') -Exe $exe -Scenario $scenario.name -Rounds $scenario.rounds -ResultsDirectory $directory
    }
}
