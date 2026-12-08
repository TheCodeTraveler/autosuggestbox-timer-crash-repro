# One command for a job: build the app, run every scenario, then compare the results with eng/expected.json.
# The CI workflow calls this script stage by stage, so a local run and CI use the same build arguments.
param(
    [Parameter(Mandatory)][string]$Job,
    [string]$ExpectedFile = (Join-Path $PSScriptRoot 'expected.json'),
    [ValidateSet('All', 'Build', 'Run', 'Assert')][string]$Stage = 'All'
)
$ErrorActionPreference = 'Stop'

$expected = Get-Content $ExpectedFile -Raw | ConvertFrom-Json
$jobDefinition = $expected.jobs.$Job
if ($null -eq $jobDefinition) { throw "Unknown job '$Job'." }
$repositoryRoot = Split-Path $PSScriptRoot -Parent

if ($Stage -in 'All', 'Build') {
    $buildArguments = @($jobDefinition.buildArguments -split ' ' | Where-Object { $_ })
    dotnet build (Join-Path $repositoryRoot $jobDefinition.project) -c Release -o (Join-Path $repositoryRoot 'artifacts/app') @buildArguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE." }
}

if ($Stage -in 'All', 'Run') {
    & (Join-Path $PSScriptRoot 'run-job.ps1') -Job $Job -ExpectedFile $ExpectedFile
}

if ($Stage -in 'All', 'Assert') {
    & (Join-Path $PSScriptRoot 'assert-results.ps1') -Job $Job -ExpectedFile $ExpectedFile
    exit $LASTEXITCODE
}
