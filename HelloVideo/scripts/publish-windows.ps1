param(
    [ValidateSet("win-x64", "win-x86", "win-arm64")]
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"
$project = Join-Path $PSScriptRoot "..\HelloVideo.csproj"
$output = Join-Path $PSScriptRoot "..\publish\$Runtime"
dotnet publish $project -c Release -r $Runtime --self-contained true -o $output
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "Published to $output"
