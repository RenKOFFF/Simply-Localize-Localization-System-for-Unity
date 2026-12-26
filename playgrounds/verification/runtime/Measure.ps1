param(
    [Parameter(Mandatory)] [string] $Project,
    [string] $CompareProject,
    [ValidateRange(1,20)] [int] $Runs = 3
)
$ErrorActionPreference = 'Stop'
$launcher = (Resolve-Path -LiteralPath "$PSScriptRoot/../run_isolated.py").Path
$header = 'mode,run,phase,ms,maxFrameMs,frames,frameAllocBytes,heapUsedBytes,unityAllocatedBytes,refreshes,events,languageEvents,resources,peakUnityBytes'
$projects = @((Resolve-Path -LiteralPath $Project).Path)
if ($CompareProject) {
    $second = (Resolve-Path -LiteralPath $CompareProject).Path
    if ($projects -contains $second) { throw 'Comparison requires two different projects.' }
    $projects += $second
}
$samples = @{}
foreach ($directory in $projects) {
    $samples[$directory] = [Collections.Generic.List[string]]::new()
    $samples[$directory].Add($header)
}
foreach ($i in 1..$Runs) {
    foreach ($mode in 'plain', 'pack') {
        foreach ($directory in $projects) {
            $player = (Resolve-Path -LiteralPath "$directory/Build/Probe.exe").Path
            $log = "$directory/$mode-$i.log"
            & python $launcher --timeout 180 $player -force-d3d11 -screen-fullscreen 0 -screen-width 1280 -screen-height 720 -slMode $mode -logFile $log -testResults "$directory/$mode-$i.xml"
            if ($LASTEXITCODE -ne 0 -or !(Select-String -LiteralPath $log -Pattern '^RUNTIME_PASS ' -Quiet)) {
                throw "Player or isolation failed. See $log"
            }
            $rows = @(Select-String -LiteralPath $log -Pattern '^SL_SAMPLE ')
            if ($rows.Count -ne 64) { throw "Incomplete samples in $log" }
            foreach ($line in $rows) {
                $samples[$directory].Add("$mode,$i," + $line.Line.Substring(10))
            }
        }
    }
    # Alternate which build is first to reduce bias from changing machine load.
    [Array]::Reverse($projects)
}
foreach ($directory in $projects) {
    $samples[$directory] | Set-Content -LiteralPath "$directory/samples.csv" -Encoding ASCII
    Write-Output "Results in $directory/samples.csv"
}
