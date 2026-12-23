param([string]$Dotnet = 'dotnet', [string]$ServiceKeys = $env:WINFUSE_SERVICE_CONFIG)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$publishArgs = @('publish', (Join-Path $projectRoot 'src/Luma.App/Luma.App.csproj'), '-c', 'Release', '-p:Platform=x64', '-o', (Join-Path $projectRoot 'artifacts/win-x64'))
if ($ServiceKeys) {
    $resolvedServiceKeys = (Resolve-Path -LiteralPath $ServiceKeys).Path
    $publishArgs += "-p:WinfuseServiceKeys=$resolvedServiceKeys"
}
& $Dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
Write-Host 'Ready: artifacts/win-x64/Winfuse.exe'
