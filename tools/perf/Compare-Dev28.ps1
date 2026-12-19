#requires -Version 5.1
# Aggregate the original observations, not per-run percentiles.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Results, [switch]$FailOnRegression)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $Results).Path
$meta = Get-Content -LiteralPath (Join-Path $root 'run.json') -Raw | ConvertFrom-Json
if (!$meta.patchSha256) { throw 'Comparison requires a run with -Patch.' }
$raw = @{baseline=@(); candidate=@()}
$checks = New-Object 'System.Collections.Generic.List[object]'
function Add-PerfCheck($level,$test,$actual,$goal,[bool]$pass) {
    $checks.Add([pscustomobject]@{level=$level;test=$test;actual=$actual;goal=$goal;pass=$pass})
}
function Get-PerfQuantile($values, [int]$percent) {
    $sorted = [double[]]@($values)
    [Array]::Sort($sorted)
    return [math]::Round($sorted[[int][math]::Ceiling($sorted.Length*$percent/100)-1],4)
}
function Get-PerfCalls($group, [string]$name) {
    $count = 0
    foreach ($row in $group) {
        $entry = $row.Paths.PSObject.Properties[$name]
        if ($null -ne $entry) { $count += $entry.Value.Calls }
    }
    return $count
}
for ($i=1; $i -le $meta.repeat; $i++) {
    foreach ($label in 'baseline','candidate') {
        $sub = Join-Path $root "$i-$label"
        $rows = Get-Content -LiteralPath (Join-Path $sub 'samples.json') -Raw | ConvertFrom-Json
        $raw[$label] += @($rows)
        $info = Get-Content -LiteralPath (Join-Path $sub 'environment.json') -Raw | ConvertFrom-Json
        $ok = @($info.windows | Where-Object { $_.EnableRowVirtualization -and $_.EnableColumnVirtualization -and
            $_.Virtual -and $_.CanContentScroll -and $_.Items -eq 12 -and $_.Realized -gt 0 })
        Add-PerfCheck required "$i-$label.verifiedGrids" $ok.Count 4 ($ok.Count -eq 4)
        $flowFile = Join-Path $sub 'flow.json'
        if ($meta.PSObject.Properties['verifyFlow'] -and $meta.verifyFlow) {
            $flows = Get-Content -LiteralPath $flowFile -Raw | ConvertFrom-Json
            Add-PerfCheck required "$i-$label.flowCount" $flows.Count 6 ($flows.Count -eq 6)
            foreach ($style in 'Dashboard','Legacy') {
                foreach ($operation in 'NewFile','Unchanged','Manual') {
                    $flow = @($flows | Where-Object Scenario -eq "$style.$operation")
                    if ($flow.Count -ne 1) { throw "Missing or duplicate flow: $style.$operation" }
                    $load = [int]($operation -ne 'Unchanged')
                    $manual = [int]($operation -eq 'Manual')
                    $calls = @{Tick=1-$manual; Manual=$manual; OfflineStats=$load}
                    if ($meta.trace) {
                        $calls.Scan=1
                        $calls.Load=$calls.Prepare=$calls.ReadFile=$calls.Metadata=$calls.Record=$load
                        $calls.Apply=2*$load
                        $calls.Columns=0
                        $calls.Session=0
                    }
                    $errors = @($calls.Keys | Sort-Object | Where-Object { (Get-PerfCalls $flow $_) -ne $calls[$_] })
                    Add-PerfCheck required "$i-$label.$style.$operation" ($errors -join ',') 'no mismatched calls' (!$errors.Count)
                }
            }
        }
    }
    foreach ($image in 'Dashboard-first','Dashboard-updated','Legacy-first','Legacy-updated','Legacy-mirrored') {
        $beforeHash = (Get-FileHash -LiteralPath (Join-Path $root "$i-baseline\$image.png")).Hash
        $afterHash = (Get-FileHash -LiteralPath (Join-Path $root "$i-candidate\$image.png")).Hash
        Add-PerfCheck review "$i.$image.png" $afterHash $beforeHash ($beforeHash -eq $afterHash)
    }
}
$scenarios = @('Dashboard.Apply','Dashboard.Resize','Dashboard.CancelSettings','Dashboard.SameColumns','Dashboard.Language',
    'Legacy.Apply','Legacy.Resize','Legacy.CancelSettings','Legacy.SameColumns','Legacy.Mirror','Legacy.Language',
    'Poll.NoPath','Poll.Flat','Poll.Tree','Poll.Session30')
if ($meta.timerTicks -gt 0) { $scenarios += 'Clock.1s' }
$table = foreach ($scenario in $scenarios) {
    $a = @($raw.baseline | Where-Object Scenario -eq $scenario)
    $b = @($raw.candidate | Where-Object Scenario -eq $scenario)
    $target = if ($scenario -eq 'Clock.1s') { $meta.timerTicks } else { $meta.iterations }
    if ($a.Count -ne $b.Count -or $b.Count -ne $target*$meta.repeat) { throw "Sample count mismatch: $scenario" }
    $row = [ordered]@{scenario=$scenario; n=$a.Count}
    foreach ($field in 'SyncMs','InputMs','IdleMs','ThroughIdleKB') {
        foreach ($q in 50,95) {
            $before=Get-PerfQuantile $a.$field $q
            $after=Get-PerfQuantile $b.$field $q
            $row["before$field$q"]=$before
            $row["after$field$q"]=$after
            $row["changePct$field$q"]=if ($before -gt 0) { [math]::Round(($after/$before-1)*100,2) }
        }
    }
    $row['beforeOver50ms']=@($a | Where-Object InputMs -gt 50).Count
    $row['afterOver50ms']=@($b | Where-Object InputMs -gt 50).Count
    $row['beforeColumnEvents']=($a.ColumnEvents | Measure-Object -Sum).Sum
    $row['afterColumnEvents']=($b.ColumnEvents | Measure-Object -Sum).Sum
    Add-PerfCheck required "$scenario.columnEvents" $row.afterColumnEvents 0 ($row.afterColumnEvents -eq 0)
    if ($scenario -match '\.(Apply|SameColumns|Mirror|Language|CancelSettings)$') {
        foreach ($metric in 'IdleMs50','ThroughIdleKB50') {
            $goal=[math]::Round($row["before$metric"]*0.80,4)
            $v=$row["after$metric"]
            Add-PerfCheck target "$scenario.$metric" $v "<= $goal" ($v -le $goal)
        }
    }
    if ($scenario -match '\.Resize$') {
        $limit = [math]::Round($row.beforeInputMs95*1.10+5,4)
        Add-PerfCheck review "$scenario.input95" $row.afterInputMs95 "<= $limit" ($row.afterInputMs95 -le $limit)
    }
    if ($scenario -like 'Poll.*' -or $scenario -eq 'Clock.1s') {
        Add-PerfCheck target "$scenario.input95" $row.afterInputMs95 '<= 5 ms' ($row.afterInputMs95 -le 5)
    }
    if ($meta.trace) {
        $expected = @{Columns=0; AddColumn=0}
        if ($scenario -like '*.SameColumns' -or $scenario -eq 'Legacy.Mirror' -or $scenario -eq 'Legacy.Language') {
            $expected.Columns=$b.Count
        }
        if ($scenario -eq 'Dashboard.Language') { $expected.Columns=$b.Count }
        if ($scenario -match '\.Apply$') {
            $expected.Apply=$expected.Kde=$expected.Text=$expected.WinChart=$b.Count
            $expected.LegacyRows=$expected.DashRows=0
            if ($scenario -eq 'Dashboard.Apply') { $expected.DashRows=$expected.FilterLabels=$b.Count }
            else { $expected.LegacyRows=$b.Count }
        }
        if ($scenario -like '*.Resize') { $expected.MeasureLabels=0 }
        if ($scenario -like '*.CancelSettings') { $expected.InitHistory=$expected.DashRows=$expected.LegacyRows=0 }
        if ($scenario -like 'Poll.*' -or $scenario -eq 'Clock.1s') {
            $expected.Tick=$b.Count
            $expected.Load=$expected.Apply=$expected.Session=0
            if ($scenario -ne 'Poll.NoPath') {
                $foreground = ($b.UiScans | Measure-Object -Sum).Sum
                $background = ($b.WorkerScans | Measure-Object -Sum).Sum
                Add-PerfCheck required "$scenario.uiScans" $foreground 0 ($foreground -eq 0)
                Add-PerfCheck required "$scenario.workerScans" $background $b.Count ($background -eq $b.Count)
            }
            if ($scenario -eq 'Poll.Session30') { $expected.Session=$b.Count }
            if ($scenario -eq 'Clock.1s') { $expected.Session=[math]::Floor($meta.timerTicks/30)*$meta.repeat }
        }
        foreach ($key in $expected.Keys | Sort-Object) {
            $actual=Get-PerfCalls $b $key
            Add-PerfCheck required "$scenario.$key" $actual $expected[$key] ($actual -eq $expected[$key])
        }
    }
    [pscustomobject]$row
}
$table | Export-Csv -LiteralPath (Join-Path $root 'comparison.csv') -Encoding UTF8 -NoTypeInformation
$checks | Export-Csv -LiteralPath (Join-Path $root 'checks.csv') -Encoding UTF8 -NoTypeInformation
$table | Format-Table scenario,n,beforeInputMs95,afterInputMs95,beforeIdleMs50,afterIdleMs50,changePctThroughIdleKB50 -AutoSize
$misses = @($checks | Where-Object { !$_.pass })
$misses | Format-Table level,test,actual,goal -AutoSize
if (!$meta.trace) { Write-Warning 'Detailed path counts disabled.' }
if ($meta.iterations -lt 20) { Write-Warning 'Short exploratory run. Use >=20 iterations for p95.' }
if ($FailOnRegression -and @($misses | Where-Object { $_.level -ne 'review' }).Count) { throw 'See checks.csv.' }
