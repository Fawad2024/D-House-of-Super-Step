<#
.SYNOPSIS
  Publishes the desktop application as a self-contained Windows x64 build (no .NET installation needed on the shop PC),
  then compiles the Inno Setup installer if Inno Setup 6 is installed.
  With -Server, also publishes the optional shop server (network mode) to artifacts\publish\server; install it on
  the server computer with build\server\Install-ApexServer.ps1.
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build\publish.ps1
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build\publish.ps1 -Server
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build\publish.ps1 -Brand another-shoe-shop
  Builds the same engine for another retailer's brand pack (Brands\another-shoe-shop).
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build\publish.ps1 -UpdateKey D:\ApexKeys\apex-updates-2026-1.private.pem -ReleaseNotes notes.txt
  Also writes the signed update file (.apexupdate) beside the installer. Raise <Version> in Directory.Build.props first.
#>
param(
    [string]$Configuration = 'Release',
    [string]$Brand = 'd-house-of-super-steps',
    [switch]$SkipInstaller,
    # Sign the installer as a program update (the key stays outside the repository; it is only read here).
    [string]$UpdateKey,
    [string]$ReleaseNotes,
    [string]$MinimumVersion = '1.0.0',
    [string]$PackageUrl,
    [switch]$Server
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$brandFolder = Join-Path $root "Brands\$Brand"
if (-not (Test-Path (Join-Path $brandFolder 'brand.json'))) { throw "Brand pack not found: $brandFolder (brand.json and Brand.props)." }
$brandInfo = Get-Content (Join-Path $brandFolder 'brand.json') -Raw | ConvertFrom-Json

if ($Server) {
    $serverDir = Join-Path $root 'artifacts\publish\server'
    if (Test-Path $serverDir) { Remove-Item -Recurse -Force $serverDir }
    dotnet publish (Join-Path $root 'src\Apex.SolePOS.Api\Apex.SolePOS.Api.csproj') `
        -c $Configuration -r win-x64 --self-contained true -p:DebugType=None "-p:ApexBrand=$Brand" -o $serverDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish (server) failed with exit code $LASTEXITCODE" }
    # The server's settings are written by Install-ApexServer.ps1; the development settings are not shipped.
    Remove-Item (Join-Path $serverDir 'appsettings.Development.json') -ErrorAction SilentlyContinue
    Write-Host "Server published to $serverDir"
}
if ($UpdateKey) {
    if (-not (Test-Path $UpdateKey)) { throw "Update key not found: $UpdateKey" }
    if (-not $ReleaseNotes -or -not (Test-Path $ReleaseNotes)) { throw 'An update needs -ReleaseNotes (a text file, one change per line).' }
    if ($SkipInstaller) { throw 'An update needs the installer; leave out -SkipInstaller.' }
}
$publishDir = Join-Path $root 'artifacts\publish\desktop'

if (Test-Path $publishDir) { Remove-Item -Recurse -Force $publishDir }

dotnet publish (Join-Path $root 'src\Apex.SolePOS.Desktop\Apex.SolePOS.Desktop.csproj') `
    -c $Configuration -r win-x64 --self-contained true `
    -p:PublishReadyToRun=true `
    -p:DebugType=None `
    "-p:ApexBrand=$Brand" `
    -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }
Write-Host "Published to $publishDir"

if ($SkipInstaller) { return }
$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    Write-Warning 'Inno Setup 6 was not found; the installer was not built. Install it from https://jrsoftware.org/isinfo.php and run this script again.'
    if ($UpdateKey) { throw 'The update was not signed because there is no installer.' }
    return
}
$version = (dotnet msbuild (Join-Path $root 'src\Apex.SolePOS.Desktop\Apex.SolePOS.Desktop.csproj') -getProperty:Version).Trim()
$brandIcon = (dotnet msbuild (Join-Path $root 'src\Apex.SolePOS.Desktop\Apex.SolePOS.Desktop.csproj') "-p:ApexBrand=$Brand" -getProperty:BrandIcon).Trim()
$images = [IO.Path]::GetFullPath((Join-Path $brandFolder $brandInfo.installer.images))
$appId = '{{' + $brandInfo.installer.appId.Trim('{', '}') + '}'
& $iscc "/DBrandAppName=$($brandInfo.applicationName)" "/DBrandAppId=$appId" "/DBrandFileName=$($brandInfo.installer.fileName)" `
    "/DAppVersion=$version" "/DBrandIcon=$brandIcon" "/DBrandImages=$images" (Join-Path $root 'installer\ApexSolePOS.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed with exit code $LASTEXITCODE" }
if ($UpdateKey) {
    $package = Join-Path $root "artifacts\installer\$($brandInfo.installer.fileName)-$version.exe"
    $signArgs = @('sign-update', '--key', $UpdateKey, '--package', $package, '--brand', $brandInfo.id, '--version', $version,
        '--minimum', $MinimumVersion, '--migrations', (Join-Path $root 'src\Apex.SolePOS.Persistence\Migrations'), '--notes', $ReleaseNotes)
    if ($PackageUrl) { $signArgs += @('--url', $PackageUrl) }
    dotnet run --project (Join-Path $root 'tools\Apex.SolePOS.LicenseGenerator') -- @signArgs
    if ($LASTEXITCODE -ne 0) { throw "Signing the update failed with exit code $LASTEXITCODE" }
}
