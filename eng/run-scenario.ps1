# Runs one scenario in its own process and writes process.json next to progress.log and result.json.
param(
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string]$Scenario,
    [Parameter(Mandatory)][int]$Rounds,
    [Parameter(Mandatory)][string]$ResultsDirectory,
    [int]$TimeoutSeconds = 240
)
$ErrorActionPreference = 'Stop'

New-Item -ItemType Directory -Force -Path $ResultsDirectory | Out-Null
$ResultsDirectory = (Resolve-Path $ResultsDirectory).Path
$exeName = [IO.Path]::GetFileName($Exe)
$dumpDirectory = Join-Path $ResultsDirectory 'dumps'
New-Item -ItemType Directory -Force -Path $dumpDirectory | Out-Null

# Same registry setup as a crash-dump collection step: minidump on crash, no Windows Error Reporting dialog.
$werRoot = 'HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting'
try {
    New-Item -Path "$werRoot\LocalDumps\$exeName" -Force | Out-Null
    Set-ItemProperty -Path "$werRoot\LocalDumps\$exeName" -Name DumpFolder -Value $dumpDirectory
    Set-ItemProperty -Path "$werRoot\LocalDumps\$exeName" -Name DumpType -Value 1 -Type DWord
    Set-ItemProperty -Path "$werRoot\LocalDumps\$exeName" -Name DumpCount -Value 10 -Type DWord
    Set-ItemProperty -Path $werRoot -Name DontShowUI -Value 1 -Type DWord
} catch {
    Write-Output "::warning::Could not configure crash dumps: $($_.Exception.Message)"
}

$start = Get-Date
$arguments = @('--scenario', $Scenario, '--rounds', $Rounds, '--results', "`"$ResultsDirectory`"")
$process = Start-Process -FilePath $Exe -ArgumentList $arguments -WorkingDirectory (Split-Path $Exe) -PassThru
$didExit = $process.WaitForExit($TimeoutSeconds * 1000)
if (-not $didExit) {
    $process.Kill()
    $process.WaitForExit()
}
$exitCode = $process.ExitCode
Start-Sleep -Seconds 2

$faultingModule = $null; $faultingModuleVersion = $null; $exceptionCode = $null; $faultOffset = $null
$events = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'Application Error'; Id = 1000; StartTime = $start } -ErrorAction SilentlyContinue |
    Where-Object { $_.Message -like "*$exeName*" }
$crashEvent = $events | Select-Object -First 1
if ($null -ne $crashEvent) {
    $message = $crashEvent.Message
    if ($message -match 'Faulting module name:\s*([^,\r\n]+),\s*version:\s*([^,\r\n]+)') { $faultingModule = $Matches[1].Trim(); $faultingModuleVersion = $Matches[2].Trim() }
    if ($message -match 'Exception code:\s*(\S+)') { $exceptionCode = $Matches[1].Trim() }
    if ($message -match 'Fault offset:\s*(\S+)') { $faultOffset = $Matches[1].Trim() }
}

$progressPath = Join-Path $ResultsDirectory 'progress.log'
$lastProgressLine = if (Test-Path $progressPath) { (Get-Content $progressPath | Select-Object -Last 1) } else { $null }

# Informational only: symbols for a self-contained Microsoft.UI.Xaml.dll may be unavailable.
$topFrames = $null
$cdb = 'C:\Program Files (x86)\Windows Kits\10\Debuggers\x64\cdb.exe'
$dump = Get-ChildItem $dumpDirectory -Filter '*.dmp' -ErrorAction SilentlyContinue | Select-Object -First 1
if ($null -ne $dump -and (Test-Path $cdb)) {
    $env:_NT_SYMBOL_PATH = 'srv*C:\symbols*https://msdl.microsoft.com/download/symbols'
    $topFrames = (& $cdb -z $dump.FullName -c '.ecxr; kb 8; q' 2>&1 | Out-String)
    Set-Content -Path (Join-Path $ResultsDirectory 'cdb.txt') -Value $topFrames
}

$processInfo = [ordered]@{
    scenario               = $Scenario
    timedOut               = (-not $didExit)
    exitCode               = $exitCode
    exitCodeHex            = ('0x{0:X8}' -f ($exitCode -band 0xFFFFFFFF))
    faultingModule         = $faultingModule
    faultingModuleVersion  = $faultingModuleVersion
    exceptionCode          = $exceptionCode
    faultOffset            = $faultOffset
    lastProgressLine       = $lastProgressLine
    hasDump                = ($null -ne $dump)
}
$processInfo | ConvertTo-Json | Set-Content -Path (Join-Path $ResultsDirectory 'process.json')
Write-Output "$Scenario -> exit $($processInfo.exitCodeHex); module=$faultingModule; last='$lastProgressLine'"
