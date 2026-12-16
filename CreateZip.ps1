param(
    [string]$TargetPath,
    [string]$ProjectDir
)

$ErrorActionPreference = "Stop"
$ProjectDir = $ProjectDir.TrimEnd('\', '/')

$staging = Join-Path $env:TEMP "SailwindPerformanceZipStaging"
if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
New-Item -ItemType Directory -Path "$staging\SailwindPerformance" | Out-Null

Copy-Item $TargetPath "$staging\SailwindPerformance\"
Copy-Item "$ProjectDir\LICENSE" "$staging\SailwindPerformance\LICENSE.txt"

$zipPath = "$ProjectDir\bin\Release\SailwindPerformance.zip"
New-Item -ItemType Directory -Path (Split-Path $zipPath) -Force | Out-Null
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }

Compress-Archive -Path "$staging\SailwindPerformance" -DestinationPath $zipPath
Remove-Item $staging -Recurse -Force

Write-Host "Created release zip: $zipPath"
