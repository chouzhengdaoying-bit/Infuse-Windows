param([Parameter(Mandatory=$true)][string]$Fxc,[Parameter(Mandatory=$true)][string]$WindowsSdkInclude)
$ErrorActionPreference='Stop'
$shader=Join-Path (Split-Path $PSScriptRoot -Parent) 'src/Luma.App/Assets/Shaders/GlassRefraction.hlsl'
$output=[System.IO.Path]::ChangeExtension($shader,'.cso')
$library=Join-Path ([System.IO.Path]::GetTempPath()) ('winfuse-glass-'+[Guid]::NewGuid().ToString('N')+'.fxlib')
try {
    & $Fxc $shader /nologo /O3 /T lib_4_0 /D D2D_FUNCTION /D D2D_ENTRY=main /Fl $library /I $WindowsSdkInclude
    if($LASTEXITCODE-ne 0){throw 'Shader function compilation failed'}
    & $Fxc $shader /nologo /O3 /T ps_4_0 /D D2D_FULL_SHADER /D D2D_ENTRY=main /E main /setprivate $library /Fo $output /I $WindowsSdkInclude
    if($LASTEXITCODE-ne 0){throw 'Shader compilation failed'}
} finally {if(Test-Path -LiteralPath $library){Remove-Item -LiteralPath $library}}
