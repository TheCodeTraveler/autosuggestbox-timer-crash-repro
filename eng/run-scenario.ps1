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
# Reading Handle keeps the process handle so ExitCode stays readable after exit.
$null = $process.Handle
$didExit = $process.WaitForExit($TimeoutSeconds * 1000)
if (-not $didExit) {
    $process.Kill()
    $process.WaitForExit()
}
$exitCode = $process.ExitCode
$exitCodeHex = '0x{0:X8}' -f ($exitCode -band 0xFFFFFFFF)

function Get-CrashEvent {
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'Application Error'; Id = 1000; StartTime = $start } -ErrorAction SilentlyContinue |
        Where-Object { $_.Message -like "*$exeName*" } | Select-Object -First 1
}

# Windows writes the crash event a little after the process exits, so poll for it after an access violation.
$crashEvent = $null
if ($exitCodeHex -eq '0xC0000005') {
    for ($attempt = 0; $attempt -lt 20 -and $null -eq $crashEvent; $attempt++) {
        $crashEvent = Get-CrashEvent
        if ($null -eq $crashEvent) { Start-Sleep -Seconds 1 }
    }
}
else {
    Start-Sleep -Seconds 2
    $crashEvent = Get-CrashEvent
}

$faultingModule = $null; $faultingModuleVersion = $null; $exceptionCode = $null; $faultOffset = $null
if ($null -ne $crashEvent) {
    $message = $crashEvent.Message
    if ($message -match 'Faulting module name:\s*([^,\r\n]+),\s*version:\s*([^,\r\n]+)') { $faultingModule = $Matches[1].Trim(); $faultingModuleVersion = $Matches[2].Trim() }
    if ($message -match 'Exception code:\s*(\S+)') { $exceptionCode = $Matches[1].Trim() }
    if ($message -match 'Fault offset:\s*(\S+)') { $faultOffset = $Matches[1].Trim() }
}

$progressPath = Join-Path $ResultsDirectory 'progress.log'
# Cast to string: Get-Content output carries PowerShell note properties that Windows PowerShell 5.1 serializes as an object.
$lastProgressLine = if (Test-Path $progressPath) { [string](Get-Content -LiteralPath $progressPath -Tail 1) } else { $null }

# Informational only: symbols for a self-contained Microsoft.UI.Xaml.dll may be unavailable, so a debugger problem never fails the run.
$topFrames = $null
$cdb = 'C:\Program Files (x86)\Windows Kits\10\Debuggers\x64\cdb.exe'
$dump = Get-ChildItem $dumpDirectory -Filter '*.dmp' -ErrorAction SilentlyContinue | Select-Object -First 1
if ($null -ne $dump -and (Test-Path $cdb)) {
    $previousPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $env:_NT_SYMBOL_PATH = 'srv*C:\symbols*https://msdl.microsoft.com/download/symbols'
        $cdbOutput = Join-Path $ResultsDirectory 'cdb.txt'
        $cdbProcess = Start-Process -FilePath $cdb -ArgumentList @('-z', "`"$($dump.FullName)`"", '-c', '".ecxr; kb 8; q"') -RedirectStandardOutput $cdbOutput -NoNewWindow -PassThru
        $null = $cdbProcess.Handle
        if (-not $cdbProcess.WaitForExit(120000)) {
            $cdbProcess.Kill()
            Write-Output '::warning::cdb did not finish within 120 s and was stopped.'
        }
        $topFrames = Get-Content $cdbOutput -Raw -ErrorAction SilentlyContinue
    }
    catch {
        Write-Output "::warning::cdb failed: $($_.Exception.Message)"
    }
    finally {
        $ErrorActionPreference = $previousPreference
    }
}

$processInfo = [ordered]@{
    scenario               = $Scenario
    timedOut               = (-not $didExit)
    exitCode               = $exitCode
    exitCodeHex            = $exitCodeHex
    faultingModule         = $faultingModule
    faultingModuleVersion  = $faultingModuleVersion
    exceptionCode          = $exceptionCode
    faultOffset            = $faultOffset
    lastProgressLine       = $lastProgressLine
    hasDump                = ($null -ne $dump)
}
$processInfo | ConvertTo-Json | Set-Content -Path (Join-Path $ResultsDirectory 'process.json')
Write-Output "$Scenario -> exit $($processInfo.exitCodeHex); module=$faultingModule; last='$lastProgressLine'"
