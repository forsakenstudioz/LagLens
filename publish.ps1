# Builds dist\LagLens.exe: one self-contained file (no .NET install needed on the target PC).
# Deliberately NOT compressed: a compressed single file unpacks its code into private memory
# (about 79 MB in Task Manager); uncompressed, Windows maps it from the file (about 23 MB).
param([string]$Out = (Join-Path $PSScriptRoot 'dist'))
$ErrorActionPreference = 'Stop'
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = 'C:\Program Files\dotnet\dotnet.exe' }
& $dotnet publish (Join-Path $PSScriptRoot 'src\LagLens.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=false `
    -p:DebugType=none -p:GenerateDocumentationFile=false -o $Out
if ($LASTEXITCODE -ne 0) { throw "publish failed" }
Get-Item (Join-Path $Out 'LagLens.exe') | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
