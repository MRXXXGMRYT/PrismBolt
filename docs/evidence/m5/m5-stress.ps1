param(
    [string]$Repo = 'E:\PrismBolt-browser\PrismBolt',
    [string]$OutputDir = 'C:\Users\pc\AppData\Local\Temp\opencode\m5-stress-v2',
    [int]$MixedRounds = 8,
    [int]$MixedDebugJobs = 4,
    [int]$MixedReleaseJobs = 1,
    [int]$HeavyRounds = 2,
    [int]$HeavyDebugJobs = 8
)

$ErrorActionPreference = 'Stop'
$proj = Join-Path $Repo 'tests\PrismBolt.Tests\PrismBolt.Tests.csproj'
$logsDir = Join-Path $OutputDir 'logs'
$trxDir = Join-Path $OutputDir 'trx'
$summaryPath = Join-Path $OutputDir 'summary.txt'

if (-not (Test-Path -LiteralPath (Join-Path $Repo 'tests\PrismBolt.Tests\bin\Debug\net10.0\PrismBolt.Tests.dll'))) { throw 'Debug test build missing' }
if (-not (Test-Path -LiteralPath (Join-Path $Repo 'tests\PrismBolt.Tests\bin\Release\net10.0\PrismBolt.Tests.dll'))) { throw 'Release test build missing' }
if (Test-Path -LiteralPath $OutputDir) { Remove-Item -LiteralPath $OutputDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $logsDir, $trxDir | Out-Null

$script:results = New-Object System.Collections.Generic.List[object]
$script:summary = New-Object System.Collections.Generic.List[string]

function Add-Summary([string]$Line) {
    $stamp = "[{0:HH:mm:ss}] {1}" -f (Get-Date), $Line
    $script:summary.Add($stamp)
    [Console]::Out.WriteLine($stamp)
}

function Start-TestJob([string]$Config, [string]$Name) {
    $log = Join-Path $logsDir ($Name + '.log')
    $err = Join-Path $logsDir ($Name + '.err.log')
    $trxName = $Name + '.trx'
    $trxPath = Join-Path $trxDir $trxName
    $args = @(
        'test', $proj, '-c', $Config, '--no-build', '--nologo', '-v:minimal',
        '--logger', "trx;LogFileName=$trxName",
        '--results-directory', $trxDir
    )
    $p = Start-Process -FilePath 'dotnet' -ArgumentList $args -PassThru -WindowStyle Hidden -RedirectStandardOutput $log -RedirectStandardError $err
    # Cache the native handle before the process exits so ExitCode stays readable in Windows PowerShell.
    $null = $p.Handle
    Add-Summary "START round-job $Name ($Config) pid=$($p.Id)"
    return [pscustomobject]@{
        Name = $Name
        Config = $Config
        Process = $p
        Log = $log
        Err = $err
        Trx = $trxPath
        Started = Get-Date
    }
}

function Wait-Round($Jobs, [int]$Round, [int]$TimeoutSeconds = 300) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    foreach ($j in $Jobs) {
        $remainingMs = [Math]::Max(0, [int]($deadline - (Get-Date)).TotalMilliseconds)
        if (-not $j.Process.WaitForExit($remainingMs)) {
            try { $j.Process.Kill() } catch { }
            try { [void]$j.Process.WaitForExit(5000) } catch { }
        }
    }
    foreach ($j in $Jobs) {
        $j.Process.Refresh()
        $exit = if ($j.Process.HasExited) { $j.Process.ExitCode } else { 'TIMEOUT' }
        $outText = if (Test-Path -LiteralPath $j.Log) { Get-Content -LiteralPath $j.Log -Raw } else { '' }
        $errText = if (Test-Path -LiteralPath $j.Err) { Get-Content -LiteralPath $j.Err -Raw } else { '' }
        $m = [regex]::Match($outText, 'Failed:\s+(\d+),\s+Passed:\s+(\d+),\s+Skipped:\s+(\d+),\s+Total:\s+(\d+)')
        $failed = if ($m.Success) { [int]$m.Groups[1].Value } else { -1 }
        $passed = if ($m.Success) { [int]$m.Groups[2].Value } else { -1 }
        $skipped = if ($m.Success) { [int]$m.Groups[3].Value } else { -1 }
        $total = if ($m.Success) { [int]$m.Groups[4].Value } else { -1 }
        $trxOk = Test-Path -LiteralPath $j.Trx
        $ok = ($exit -eq 0) -and ($failed -eq 0) -and ($passed -eq 407) -and ($total -eq 407) -and $trxOk
        $secs = [math]::Round(((Get-Date) - $j.Started).TotalSeconds, 1)
        $result = [pscustomobject]@{
            Round = $Round; Name = $j.Name; Config = $j.Config; Exit = $exit
            Failed = $failed; Passed = $passed; Skipped = $skipped; Total = $total
            TrxOk = $trxOk; Ok = $ok; Seconds = $secs; Log = $j.Log; Err = $j.Err; Trx = $j.Trx
        }
        $script:results.Add($result)
        $status = if ($ok) { 'PASS' } else { 'FAIL' }
        Add-Summary "$status round=$Round job=$($j.Name) config=$($j.Config) exit=$exit failed=$failed passed=$passed total=$total trx=$trxOk seconds=$secs log=$($j.Log)"
        if (-not $ok) {
            Add-Summary "  --- output excerpt ($($j.Name)) ---"
            foreach ($line in (($outText + "`n" + $errText) -split "`r?`n")) {
                if ($line -match 'Failed\s+\S+|Error Message|Stack Trace|Assert\.|Exception|Failed!|Passed!|error') {
                    Add-Summary "  $line"
                }
            }
            Add-Summary "  --- end excerpt ($($j.Name)) ---"
        }
    }
}

$startedAll = Get-Date
$round = 0

for ($r = 1; $r -le $MixedRounds; $r++) {
    $round++
    Add-Summary "== Mixed round $r (Debug x$MixedDebugJobs + Release x$MixedReleaseJobs) =="
    $jobs = @()
    for ($d = 1; $d -le $MixedDebugJobs; $d++) { $jobs += Start-TestJob 'Debug' ("mixed-r{0}-d{1}" -f $r, $d) }
    for ($q = 1; $q -le $MixedReleaseJobs; $q++) { $jobs += Start-TestJob 'Release' ("mixed-r{0}-rel{1}" -f $r, $q) }
    Wait-Round $jobs $round
}

for ($r = 1; $r -le $HeavyRounds; $r++) {
    $round++
    Add-Summary "== Heavy round $r (Debug x$HeavyDebugJobs) =="
    $jobs = @()
    for ($d = 1; $d -le $HeavyDebugJobs; $d++) { $jobs += Start-TestJob 'Debug' ("heavy-r{0}-d{1}" -f $r, $d) }
    Wait-Round $jobs $round
}

$totalRuns = $script:results.Count
$passRuns = @($script:results | Where-Object { $_.Ok }).Count
$failRuns = $totalRuns - $passRuns
$elapsed = [math]::Round(((Get-Date) - $startedAll).TotalSeconds, 1)
Add-Summary "STRESS SUMMARY: runs=$totalRuns passed=$passRuns failed=$failRuns elapsed_seconds=$elapsed"
Add-Summary "Output: $OutputDir (logs=$logsDir, trx=$trxDir)"
$script:summary | Set-Content -LiteralPath $summaryPath -Encoding utf8
if ($failRuns -gt 0) { exit 1 }
exit 0
