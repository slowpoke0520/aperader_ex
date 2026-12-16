#requires -Version 5.1
<#
.SYNOPSIS
    Sample one already-running ApeRadar window. No admin rights, game files or SDK needed.
.EXAMPLE
    .\Watch-ApeRadar.ps1 -Seconds 90 -ProcessId 1234
#>
[CmdletBinding()]
param(
    [int]$ProcessId,
    [ValidateRange(2,3600)][int]$Seconds = 90,
    [ValidateRange(50,5000)][int]$IntervalMs = 250,
    [ValidateRange(50,2000)][int]$TimeoutMs = 250,
    [string]$OutDir = (Join-Path $PWD ('artifacts\watch-' + (Get-Date -Format 'yyyyMMdd-HHmmss')))
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Requires Windows.' }
$candidates = @(Get-Process -Name ApeRadar -ErrorAction SilentlyContinue |
    Where-Object { (!$ProcessId -or $_.Id -eq $ProcessId) -and $_.MainWindowHandle -ne [IntPtr]::Zero })
if ($candidates.Count -ne 1) {
    $candidates | Select-Object Id,ProcessName,StartTime | Format-Table | Out-Host
    throw 'Open a normal ApeRadar window. If more than one is open, specify -ProcessId.'
}
$p = $candidates[0]
if (Test-Path -LiteralPath $OutDir) { throw 'Choose a new result directory.' }
$folder = (New-Item -ItemType Directory -Path $OutDir).FullName
if (!('RadarWindowProbe' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class RadarWindowProbe {
    [DllImport("user32.dll", SetLastError=true)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, UIntPtr w, IntPtr l,
        uint flags, uint timeout, out UIntPtr result);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr window);
    public static int Probe(IntPtr hwnd, uint expected, uint timeout) {
        uint pid;
        if (hwnd==IntPtr.Zero || GetWindowThreadProcessId(hwnd, out pid)==0 || pid!=expected) return -1;
        UIntPtr result;
        // WM_NULL. Do not activate, move, resize or interact with controls.
        if (SendMessageTimeoutW(hwnd,0,UIntPtr.Zero,IntPtr.Zero,0x23,timeout,out result)!=IntPtr.Zero) return 0;
        int code = Marshal.GetLastWin32Error();
        return code==0 ? -2 : code;
    }
}
'@
}
$csv = Join-Path $folder 'window.csv'
$values = New-Object 'System.Collections.Generic.List[object]'
$start = $p.StartTime.ToUniversalTime().ToString('o')
$binary = (Get-FileHash -LiteralPath $p.Path).Hash
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo($p.Path).ProductVersion
$dll = [IO.Path]::ChangeExtension($p.Path,'.dll')
$dllVersion = $dllHash = ''
if (Test-Path -LiteralPath $dll -PathType Leaf) {
    # A self-contained apphost and its managed code may have been updated separately.
    $dllVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($dll).ProductVersion
    $dllHash = (Get-FileHash -LiteralPath $dll).Hash
}
[void][RadarWindowProbe]::Probe($p.MainWindowHandle,$p.Id,$TimeoutMs)
Write-Host "Sampling PID $($p.Id) for $Seconds s. Ctrl+C stops. Results: $folder"
$clock = [Diagnostics.Stopwatch]::StartNew()
$cpu = $p.TotalProcessorTime.TotalMilliseconds
$last = 0.0
try {
    while ($clock.Elapsed.TotalSeconds -lt $Seconds) {
        Start-Sleep -Milliseconds $IntervalMs
        if ($p.HasExited) { break }
        $p.Refresh()
        $hwnd = $p.MainWindowHandle
        $time = [DateTime]::UtcNow.ToString('o')
        $now = $clock.Elapsed.TotalMilliseconds
        $next = $p.TotalProcessorTime.TotalMilliseconds
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $status = [RadarWindowProbe]::Probe($hwnd,$p.Id,$TimeoutMs)
        $timer.Stop()
        $values.Add([pscustomobject]@{
            utc=$time; elapsedMs=[math]::Round($now,2); spanMs=[math]::Round($now-$last,2)
            probeMs=[math]::Round($timer.Elapsed.TotalMilliseconds,3); status=$status
            minimized=[RadarWindowProbe]::IsIconic($hwnd)
            cpuMachinePct=[math]::Round(100*($next-$cpu)/($now-$last)/[Environment]::ProcessorCount,3)
            privateMiB=[math]::Round($p.PrivateMemorySize64/1MB,2)
            workingSetMiB=[math]::Round($p.WorkingSet64/1MB,2); handles=$p.HandleCount
        })
        $cpu=$next
        $last=$now
    }
} finally {
    $values | Export-Csv -NoTypeInformation -Encoding UTF8 -LiteralPath $csv
    $valid = @($values | Where-Object { $_.status -eq 0 } | Sort-Object probeMs)
    $summary = [ordered]@{
        pid=$p.Id; startedUtc=$start; exeVersion=$version; exeSha256=$binary
        dllVersion=$dllVersion; dllSha256=$dllHash; requestedSeconds=$Seconds
        intervalMs=$IntervalMs; timeoutMs=$TimeoutMs; count=$values.Count
        failedOrTimedOut=$values.Count-$valid.Count
        minimizedSamples=@($values | Where-Object minimized).Count
        successfulOver50ms=@($valid | Where-Object { $_.probeMs -gt 50 }).Count
    }
    if ($valid.Count) {
        foreach ($percent in 50,95,99,100) {
            $summary["successP$percent"]=$valid[[int][math]::Ceiling($percent*$valid.Count/100)-1].probeMs
        }
    }
    $summary | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $folder 'window.json') -Encoding UTF8
    [pscustomobject]$summary | Format-List
}
