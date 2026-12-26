# Unity 6.0, Windows x64, Mono. Each invocation gets its own project and Player data.
param(
    [Parameter(Mandatory)] [string] $UnityEditor,
    [string] $PackageDirectory = "$PSScriptRoot/../../../src/SimplyLocalize",
    [string] $ResultsDirectory = [IO.Path]::GetTempPath(),
    [ValidateRange(1,20)] [int] $Runs = 3,
    [switch] $Development
)
$ErrorActionPreference = 'Stop'
$launcher = (Resolve-Path -LiteralPath "$PSScriptRoot/../run_isolated.py").Path
$package = (Resolve-Path -LiteralPath $PackageDirectory).Path.Replace('\', '/')
$project = [IO.Path]::GetFullPath((Join-Path $ResultsDirectory ("SLR-" + [guid]::NewGuid().ToString("N").Substring(0,10))))
if (Test-Path -LiteralPath $project) { throw "Existing project at $project" }
Write-Output "Benchmark directory $project"
foreach ($dir in 'Assets/Editor', 'Packages', 'ProjectSettings') {
    [IO.Directory]::CreateDirectory((Join-Path $project $dir)) | Out-Null
}
$utf8 = [Text.UTF8Encoding]::new($false)
$deps = @{ 'com.renkoff.simply-localize' = "file:$package"; 'com.unity.ugui' = '2.0.0' }
[IO.File]::WriteAllText("$project/Packages/manifest.json", (@{ dependencies = $deps } | ConvertTo-Json), $utf8)
[IO.File]::WriteAllText("$project/ProjectSettings/ProjectVersion.txt", "m_EditorVersion: 6000.0.62f1", $utf8)
Copy-Item -Path "$PSScriptRoot/*.cs" -Destination "$project/Assets"
Copy-Item -Path "$PSScriptRoot/Editor/*.cs" -Destination "$project/Assets/Editor"

$flags = @()
if ($Development) { $flags += '-slDevelopment' }
& python $launcher --timeout 900 (Resolve-Path -LiteralPath $UnityEditor).Path -batchmode -quit -nographics -job-worker-count 3 -buildTarget Win64 -projectPath $project -executeMethod RuntimeBuild.Run -logFile "$project/build.log" -testResults "$project/build.xml" @flags
if ($LASTEXITCODE -ne 0) { throw "Build or isolation failed. See $project/build.log" }
& "$PSScriptRoot/Measure.ps1" -Project $project -Runs $Runs
