param([string]$Dotnet = 'dotnet')
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
& $Dotnet run --project (Join-Path $projectRoot 'tests/Luma.SmokeTests/Luma.SmokeTests.csproj') -c Release
if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
