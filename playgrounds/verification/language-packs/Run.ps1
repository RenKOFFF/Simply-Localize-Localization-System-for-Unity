# Windows x64, Unity 6.0 Mono. Run from PowerShell with -UnityEditor <absolute path to Unity.exe>.
param(
    [Parameter(Mandatory)] [string] $UnityEditor,
    [string] $ResultsDirectory = [IO.Path]::GetTempPath(),
    [switch] $MeasureOnly
)
$ErrorActionPreference = 'Stop'
$UnityEditor = (Resolve-Path -LiteralPath $UnityEditor).Path
$launcher = (Resolve-Path -LiteralPath "$PSScriptRoot/../run_isolated.py").Path
$package = (Resolve-Path -LiteralPath "$PSScriptRoot/../../../src/SimplyLocalize").Path.Replace('\', '/')
$id = [guid]::NewGuid().ToString('N')
$project = [IO.Path]::GetFullPath((Join-Path $ResultsDirectory ('SLP-' + $id.Substring(0, 12))))
$company = Join-Path $env:USERPROFILE "AppData\LocalLow\SLPack-$id"
$product = Join-Path $company "Player-$id"
$packs = Join-Path $product 'SimplyLocalize\LanguagePacks'
if ((Test-Path -LiteralPath $project) -or (Test-Path -LiteralPath $company)) { throw 'Test directory already exists.' }

function Invoke-PackProcess([string] $executable, [string[]] $arguments, [int] $timeout, [string] $log) {
    & python $launcher --timeout $timeout $executable @arguments -logFile $log
    if ($LASTEXITCODE -ne 0) { throw "Process failed or desktop isolation unavailable. Exit code $LASTEXITCODE. See $log" }
}

function Assert-PackDirectory {
    foreach ($path in $company, $product, (Join-Path $product 'SimplyLocalize'), $packs) {
        $item = Get-Item -LiteralPath $path -Force
        if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Unexpected directory: $path"
        }
    }
}

function Invoke-PackPhase([string] $phase) {
    $log = Join-Path $project "$phase.log"
    Invoke-PackProcess "$project/Build/Probe.exe" @('-batchmode', '-nographics', '-slRun', $id, '-slFolder', $packs, '-slCase', $phase) 120 $log
    $result = Select-String -LiteralPath $log -Pattern "PACK_PLAYER_PASS $phase build=([0-9a-f-]{32,36}) entry=([0-9a-f]{32}) " -List
    if (!$result) { throw "Missing $phase result. See $log" }
    if ($result.Matches[0].Groups[2].Value -ne $entry) { throw 'The Player used a different entry.' }
    $script:builds += $result.Matches[0].Groups[1].Value
    Write-Output $result.Line
}

function Install-ProbeTranslation([string] $language, [string] $greeting) {
    $template = Get-Content -Raw -Encoding UTF8 -LiteralPath "$project/Templates/$language.slang.json" | ConvertFrom-Json
    $rows = $template.sets[0].entries
    $row = $rows | Where-Object { $_.entryId -eq $entry }
    if ($row.key -ne 'OldGreeting' -or $row.original -ne 'Hello {0}') { throw "Bad $language template" }
    $row.value = $greeting
    if ($language -eq 'en') {
        $settings = $rows | Where-Object { $_.key -eq 'Settings' }
        $settings.value = 'Options'
    }
    $file = "$language.slang.json"
    [IO.File]::WriteAllText("$project/Templates/translated-$file", ($template | ConvertTo-Json -Depth 10), $utf8)
    [IO.File]::Copy("$project/Templates/translated-$file", (Join-Path $packs $file), $false)
}

Write-Output "Language pack verification: $project"
Write-Output "Isolated game data: $company"
$utf8 = [Text.UTF8Encoding]::new($false)
foreach ($folder in 'Assets/Editor', 'Packages', 'ProjectSettings') {
    [IO.Directory]::CreateDirectory((Join-Path $project $folder)) | Out-Null
}
$dependencies = @{ 'com.renkoff.simply-localize' = "file:$package"; 'com.unity.ugui' = '2.0.0' }
[IO.File]::WriteAllText("$project/Packages/manifest.json", (@{ dependencies = $dependencies } | ConvertTo-Json), $utf8)
[IO.File]::WriteAllLines("$project/ProjectSettings/ProjectVersion.txt", [string[]]@('m_EditorVersion: 6000.0.62f1'), $utf8)
if ($MeasureOnly) {
    Copy-Item -LiteralPath "$PSScriptRoot/Editor/LanguagePackBenchmark.cs" -Destination "$project/Assets/Editor"
    $log = "$project/benchmark.log"
    Invoke-PackProcess $UnityEditor @('-batchmode', '-nographics', '-projectPath', $project, '-executeMethod', 'LanguagePackBenchmark.Run') 600 $log
    $samples = Select-String -LiteralPath $log -Pattern '^PACK_BENCH '
    if ($samples.Count -ne 12) { throw "Incomplete benchmark. See $log" }
    $samples.Line
    return
}
Copy-Item -LiteralPath "$PSScriptRoot/Editor/LanguagePackBuild.cs" -Destination "$project/Assets/Editor"
Copy-Item -LiteralPath "$PSScriptRoot/LanguagePackProbe.cs" -Destination "$project/Assets"

$buildLog = "$project/build.log"
Invoke-PackProcess $UnityEditor @('-batchmode', '-nographics', '-quit', '-buildTarget', 'Win64', '-projectPath', $project, '-slRun', $id, '-executeMethod', 'LanguagePackBuild.Run') 900 $buildLog
$result = Select-String -LiteralPath $buildLog -Pattern 'PACK_BUILD_PASS entry=([0-9a-f]{32})' -List
if (!$result) { throw "Build did not finish. See $buildLog" }
$entry = $result.Matches[0].Groups[1].Value
$builds = @()
$files = (Get-ChildItem -LiteralPath "$project/Build" -Recurse -File | Sort-Object FullName).FullName
$before = (Get-FileHash -LiteralPath $files).Hash -join ','
Invoke-PackPhase 'initial'
Assert-PackDirectory
if (Get-ChildItem -LiteralPath $packs -Force) { throw 'The new game must start with an empty pack folder.' }
Install-ProbeTranslation 'en' 'Welcome {0}'
Install-ProbeTranslation 'pl' 'Witaj {0}'
Invoke-PackPhase 'installed'
Assert-PackDirectory
foreach ($file in 'en.slang.json', 'pl.slang.json') {
    $path = Join-Path $packs $file
    if ((Get-FileHash -LiteralPath $path).Hash -ne (Get-FileHash -LiteralPath "$project/Templates/translated-$file").Hash) {
        throw "Installed file changed: $path"
    }
    Move-Item -LiteralPath $path -Destination (Join-Path $product "$file.disabled")
}
Invoke-PackPhase 'removed'
if (@($builds | Select-Object -Unique).Count -ne 1 -or $builds.Count -ne 3) { throw 'Player build GUID changed.' }
if ($before -ne ((Get-FileHash -LiteralPath $files).Hash -join ',')) { throw 'Player files changed.' }
Write-Output 'PASS: one build, three launches, stable entry ID, Polish, English overrides, fallback, independent Voice and removal.'
