#requires -Version 5.1
<#
.SYNOPSIS
  Build and measure dev.28 in disposable folders. No administrator rights or running game required.
.EXAMPLE
  .\Measure-Dev28.ps1 -RepoRoot C:\src\aperader_ex -Patch .\dev28-ui.patch -Repeat 4
.EXAMPLE
  .\Measure-Dev28.ps1 -CompareDesktop -Iterations 20 -Repeat 2
#>
[CmdletBinding()]
param(
    [string]$RepoRoot,
    [string]$Patch,
    [switch]$CompareDesktop,
    [string]$TraceTool,
    [string]$OutDir = (Join-Path $PWD ("artifacts\perf-" + (Get-Date -Format 'yyyyMMdd-HHmmss'))),
    [ValidateRange(3,500)][int]$Iterations = 30,
    [ValidateRange(0,300)][int]$TimerTicks = 31,
    [ValidateRange(1,5000)][int]$Subdirectories = 512,
    [ValidateRange(1,10)][int]$Repeat = 1,
    [switch]$NoTrace
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$base = '41c56706beb0883d3e77fd4afbf9bd50d551307b'
$candidate = ''
if ($CompareDesktop) {
    if ($Patch) { throw 'Choose -CompareDesktop or -Patch, not both.' }
    # Keep the desktop features identical. Only the roster performance change varies.
    $base = '58c3b5fbf10772e4b42cf16dc667619bdfb35555'
    $candidate = '7605cc47e34215e2d97875985023c4701f7e7e0b'
}
if ($env:OS -ne 'Windows_NT' -or ![Environment]::Is64BitProcess -or ![Environment]::UserInteractive) {
    throw 'Use a 64-bit interactive Windows desktop.'
}
if (!$RepoRoot) { $RepoRoot = Join-Path $PSScriptRoot '..\..' }
$repo = (Resolve-Path -LiteralPath $RepoRoot).Path
$probe = Join-Path $PSScriptRoot 'PerfProbe.cs'
if (!(Test-Path -LiteralPath $probe -PathType Leaf)) { throw "Missing $probe" }
if ($Patch) { $Patch = (Resolve-Path -LiteralPath $Patch).Path }
if ($TraceTool) { $TraceTool = (Resolve-Path -LiteralPath $TraceTool).Path }
$null = Get-Command git.exe,dotnet.exe
git.exe -C $repo cat-file -e "$base^{commit}"
if ($LASTEXITCODE) { throw "Missing $base. Fetch the complete codex/release-dev29 history in $repo first." }
$OutDir = [IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir))
if (Test-Path -LiteralPath $OutDir) { throw "Choose a new result directory: $OutDir" }
$null = New-Item -ItemType Directory -Path $OutDir
$utf8 = New-Object System.Text.UTF8Encoding($false)
$workspace = Join-Path ([IO.Path]::GetTempPath()) ('ap-perf-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $workspace
$archive = Join-Path $workspace 'source.zip'
Add-Type -AssemblyName System.IO.Compression.FileSystem

# Fail on source drift instead of silently measuring a different path.
function Add-PerfHooks([string]$file, [hashtable]$names) {
    $source = [IO.File]::ReadAllText($file)
    if ($file.EndsWith('\MainWindow.xaml.cs')) {
        # Run the real modal return path with a UI-only settings window. Skip detection of installed games.
        $ctor = 'ConfigWindow configWindow = new()'
        $nav = 'configWindow.NavigateTo(destination);'
        if (!$source.Contains($ctor) -or !$source.Contains($nav)) { throw 'Settings dialog path changed.' }
        $source = $source.Replace($ctor,'ConfigWindow configWindow = new(initializeRuntime: false)')
        $source = $source.Replace($nav,$nav + ' PerfProbe.AutoCancel(configWindow);')
        $real = 'new BattleRosterCoordinator()'
        if (!$source.Contains($real)) { throw 'Unexpected roster provider construction.' }
        $source = $source.Replace($real,'new BattleRosterCoordinator(new OfflineStats())')
    }
    foreach ($name in $names.Keys) {
        if ($NoTrace -and $name -notin 'Timer_Tick','BtnRefresh_Click') { continue }
        $pattern = '(?m)^[ \t]+(?:private|internal|public) (?:static )?(?:async )?(?:[\w<>\[\]?]+|\([^()]+\)) ' +
            [regex]::Escape($name) + '\([^)]*\)\s*\{'
        $hits = [regex]::Matches($source, $pattern)
        if ($hits.Count -ne 1) { throw "Expected exactly one $name in $file" }
        $source = $source.Insert($hits[0].Index + $hits[0].Length,
            ' using var __perf = global::ApeRadar.PerfProbe.Enter("' + $names[$name] + '");')
    }
    if (!$NoTrace -and $file.EndsWith('\MainWindow.xaml.cs')) {
        foreach ($grid in 'DataGridAlliesList','DataGridEnemiesList') {
            $call = "$grid.UpdateLayout();"
            if ([regex]::Matches($source,[regex]::Escape($call)).Count -ne 1) { throw "Missing or ambiguous $call" }
            $source = $source.Replace($call, 'using (PerfProbe.Enter("UpdateLayout")) ' + $call)
        }
    }
    [IO.File]::WriteAllText($file,$source,$utf8)
}

function New-PerfBuild([string]$label) {
    $tree = Join-Path $workspace $label
    [IO.Compression.ZipFile]::ExtractToDirectory($archive,$tree)
    if ($label -eq 'candidate') {
        git.exe -c core.autocrlf=false -C $tree apply --no-index --check --whitespace=nowarn -- $Patch
        if ($LASTEXITCODE) { throw 'Patch does not match the pinned baseline.' }
        git.exe -c core.autocrlf=false -C $tree apply --no-index --whitespace=nowarn -- $Patch
        if ($LASTEXITCODE) { throw 'Patch application failed.' }
    }
    $app = Join-Path $tree 'ApeRadar_EX\ApeRadar_Src\ApeRadar'
    # Replay persistence is real, but never point its cache at the user's AppData.
    $cache = Join-Path $app 'Utils\PlayerDataCache.cs'
    $source = [IO.File]::ReadAllText($cache)
    $personal = 'Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)'
    if (!$source.Contains($personal)) { throw 'Unknown player cache path.' }
    [IO.File]::WriteAllText($cache,$source.Replace($personal,'AppContext.BaseDirectory'),$utf8)
    Copy-Item -LiteralPath $probe -Destination (Join-Path $app 'PerfProbe.cs')
    Add-PerfHooks (Join-Path $app 'MainWindow.xaml.cs') @{
        Timer_Tick='Tick'; RefreshSessionSummaryAsync='Session'; RefreshDataGridColumns='Columns'
        AddRosterColumn='AddColumn'; UpdateResponsiveLayout='MainLayout'; MainWindow_SizeChanged='WindowSize'
        RefreshRosterRows='LegacyRows'; SwitchSorting='LegacySort'; ApplyBattlefieldToUI='Apply'
        ReadPlayersListAndGetDataFromServer='Load'; SwitchLanguage='Language'; OpenSettings='OpenSettings'
        InitializeHistoryAsync='InitHistory'; ApplyRosterMetadata='Metadata'; BtnRefresh_Click='Manual'
    }
    Add-PerfHooks (Join-Path $app 'Controls\DashboardMainView.xaml.cs') @{
        UpdateCompactMetricWidths='MeasureLabels'; UpdateResponsiveLayout='DashLayout'
        UpdateFilterLabels='FilterLabels'; Root_SizeChanged='DashSize'; UpdateBattlefield='DashCharts'
    }
    Add-PerfHooks (Join-Path $app 'ViewModels\DashboardViewModels.cs') @{Rebuild='DashRows'}
    Add-PerfHooks (Join-Path $app 'Utils\ChartUtils.cs') @{GetKDEChartSeries='Kde'; GetWinrateChartSeries='WinChart'}
    Add-PerfHooks (Join-Path $app 'Utils\TextUtils.cs') @{GenerateGeneralStatisticsOutputText='Text'}
    Add-PerfHooks (Join-Path $app 'Services\RosterLoadUseCase.cs') @{Prepare='Prepare'}
    Add-PerfHooks (Join-Path $app 'Utils\EncounterHistoryUtils.cs') @{RecordBattle='Record'}
    $scanner = Join-Path $app 'Utils\FileUtils.cs'
    if ([IO.File]::ReadAllText($scanner).Contains('FindLatestArenaFile(')) {
        Add-PerfHooks $scanner @{FindLatestArenaFile='Scan'; ReadTempArenaInfoFile='ReadFile'}
    } else {
        Add-PerfHooks $scanner @{GetLatestTempArenaInfoFile='Scan'; ReadTempArenaInfoFile='ReadFile'}
    }
    $log = Join-Path $OutDir "$label-build.log"
    Write-Host "Building $label (Release, win-x64)"
    dotnet.exe build (Join-Path $app 'ApeRadar.csproj') -c Release --nologo -v:minimal '-p:StartupObject=ApeRadar.PerfProbe' '-p:OutputType=Exe' '-p:DisableWinExeOutputInference=true' *> $log
    if ($LASTEXITCODE) { Get-Content -LiteralPath $log -Tail 25 | Out-Host; throw "Build failed: $log" }
    $exe = Join-Path $app 'bin\Release\net8.0-windows\win-x64\ApeRadar.exe'
    if (!(Test-Path -LiteralPath $exe)) { throw "Missing $exe" }
    return $exe
}

try {
    if ($CompareDesktop) {
        $Patch = Join-Path $OutDir 'desktop-ui.patch'
        git.exe -C $repo diff --binary --no-ext-diff --no-textconv "--output=$Patch" $base $candidate -- ApeRadar_EX/ApeRadar_Src/ApeRadar
        if ($LASTEXITCODE -or !(Get-Item -LiteralPath $Patch).Length) { throw 'Cannot export the desktop UI change.' }
    }
    git.exe -c core.autocrlf=false -C $repo archive --format=zip "--output=$archive" $base
    if ($LASTEXITCODE) { throw 'Could not export baseline.' }
    $patchHash = if ($Patch) { (Get-FileHash -LiteralPath $Patch).Hash } else { '' }
    [ordered]@{ commit=$base; candidateCommit=$candidate; patchSha256=$patchHash; probeSha256=(Get-FileHash $probe).Hash
        scriptSha256=(Get-FileHash $PSCommandPath).Hash; trace=(!$NoTrace); cpuSampling=[bool]$TraceTool; sdk=(dotnet.exe --version)
        windows=[Environment]::OSVersion.Version.ToString(); powershell=$PSVersionTable.PSVersion.ToString()
        cpu=$env:PROCESSOR_IDENTIFIER; logicalCpus=[Environment]::ProcessorCount
        iterations=$Iterations; warmup=4; timerTicks=$TimerTicks; subdirectories=$Subdirectories; verifyFlow=$true
        repeat=$Repeat; startedUtc=[DateTime]::UtcNow.ToString('o')
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $OutDir 'run.json') -Encoding utf8
    $builds = @{baseline=(New-PerfBuild 'baseline')}
    if ($Patch) { $builds['candidate'] = New-PerfBuild 'candidate' }
    $all = @()
    for ($round=1; $round -le $Repeat; $round++) {
        $order = @('baseline')
        if ($Patch) {
            if ($round % 2) { $order = @('baseline','candidate') } else { $order = @('candidate','baseline') }
        }
        foreach ($variant in $order) {
            $name = "$round-$variant"
            $destination = Join-Path $OutDir $name
            $null = New-Item -ItemType Directory -Path $destination
            Write-Host "Measuring $name"
            $exe = $builds[$variant]
            Push-Location -LiteralPath (Split-Path -Parent $exe)
            try {
                if ($TraceTool) {
                    $traceFile = Join-Path $destination 'probe.nettrace'
                    & $TraceTool collect --profile cpu-sampling --format Speedscope --show-child-io --output $traceFile -- $exe $destination $Iterations $TimerTicks $Subdirectories
                } else {
                    & $exe $destination $Iterations $TimerTicks $Subdirectories
                }
                if ($LASTEXITCODE -or !(Test-Path -LiteralPath (Join-Path $destination 'summary.csv'))) {
                    throw "Probe failed in $name. See $destination."
                }
            } finally { Pop-Location }
            $all += Import-Csv -LiteralPath (Join-Path $destination 'summary.csv') |
                Select-Object @{n='run';e={$name}},*
        }
    }
    $all | Export-Csv -LiteralPath (Join-Path $OutDir 'summary.csv') -NoTypeInformation -Encoding UTF8
    $all | Format-Table run,scenario,n,sync50,sync95,input95,idle95,uiKB50 -AutoSize
    if ($Patch) { & (Join-Path $PSScriptRoot 'Compare-Dev28.ps1') -Results $OutDir }
    Write-Host "Results: $OutDir"
} finally {
    $expected = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
    $actual = (Resolve-Path -LiteralPath $workspace).Path
    if ((Split-Path -Parent $actual).TrimEnd('\') -eq $expected -and
        (Split-Path -Leaf $actual) -match '^ap-perf-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $actual -Recurse -Force
    }
}
