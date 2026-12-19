# Dot-source this (". .\build\dev-env.ps1") when drive C: has no free space:
# keeps NuGet packages and temp files on the project drive.
$root = Split-Path -Parent $PSScriptRoot
$cache = Join-Path $root '.build-cache'
$env:NUGET_PACKAGES = Join-Path $cache 'nuget'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $cache 'http'
$env:NUGET_SCRATCH = Join-Path $cache 'temp\NuGetScratch'
$env:TEMP = Join-Path $cache 'temp'
$env:TMP = Join-Path $cache 'temp'
$env:DOTNET_CLI_HOME = Join-Path $cache 'dotnet-home'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
foreach ($dir in 'nuget','http','temp','dotnet-home') { New-Item -ItemType Directory -Force (Join-Path $cache $dir) | Out-Null }
