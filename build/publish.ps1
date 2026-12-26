<#
.SYNOPSIS
  Builds the release: publishes the program and the optional shop server as self-contained Windows x64 builds (no .NET
  installation needed on the shop PC), makes the PDF manuals, compiles the Inno Setup installer and fills release\.
.DESCRIPTION
  release\ then holds the setup file, ReleaseNotes.txt, the manuals and SHA256SUMS.txt.
  Needs the .NET SDK, PowerShell 7 and Microsoft Edge (for the PDF manuals), and Inno Setup 6.7 or later.
  Files are signed only with -CertificateThumbprint; otherwise ReleaseNotes.txt says that they are not signed.
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build\publish.ps1
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build\publish.ps1 -InnoSetup D:\Tools\InnoSetup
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
    # Uses the programs published before (artifacts\publish): only manuals, installer and checksums are made again.
    [switch]$InstallerOnly,
    # Folder of a portable or unusual Inno Setup installation (with ISCC.exe).
    [string]$InnoSetup,
    # SHA-1 thumbprint of a code-signing certificate in the Windows certificate store. Without it nothing is signed.
    [string]$CertificateThumbprint,
    [string]$TimestampUrl = 'http://timestamp.digicert.com',
    # Sign the installer as a program update (the key stays outside the repository; it is only read here).
    [string]$UpdateKey,
    [string]$ReleaseNotes,
    [string]$MinimumVersion = '1.0.0',
    [string]$PackageUrl
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$brandFolder = Join-Path $root "Brands\$Brand"
if (-not (Test-Path (Join-Path $brandFolder 'brand.json'))) { throw "Brand pack not found: $brandFolder (brand.json and Brand.props)." }
$brandInfo = Get-Content (Join-Path $brandFolder 'brand.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ($UpdateKey) {
    if (-not (Test-Path $UpdateKey)) { throw "Update key not found: $UpdateKey" }
    if (-not $ReleaseNotes -or -not (Test-Path $ReleaseNotes)) { throw 'An update needs -ReleaseNotes (a text file, one change per line).' }
    if ($SkipInstaller) { throw 'An update needs the installer; leave out -SkipInstaller.' }
}

# ---------- tools: checked before the long work ----------
$signTool = $null
if ($CertificateThumbprint) {
    $certificate = Get-Item "Cert:\CurrentUser\My\$CertificateThumbprint", "Cert:\LocalMachine\My\$CertificateThumbprint" -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $certificate) { throw "The code-signing certificate $CertificateThumbprint is not in the Windows certificate store." }
    if ($certificate.EnhancedKeyUsageList.ObjectId -notcontains '1.3.6.1.5.5.7.3.3') { throw 'This certificate is not for code signing.' }
    $signTool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
    if (-not $signTool) { throw 'signtool.exe was not found. Install the Windows SDK signing tools.' }
}
if (-not $SkipInstaller) {
    $iscc = @($InnoSetup, "${env:ProgramFiles(x86)}\Inno Setup 6", "$env:ProgramFiles\Inno Setup 6", "$env:LOCALAPPDATA\Programs\Inno Setup 6") |
        Where-Object { $_ } | ForEach-Object { Join-Path $_ 'ISCC.exe' } | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) { throw 'Inno Setup 6 was not found. Install it from https://jrsoftware.org/isinfo.php, give its folder with -InnoSetup, or use -SkipInstaller.' }
}
function Invoke-Signing([string[]]$Files) {
    & $signTool sign /sha1 $CertificateThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 @Files
    if ($LASTEXITCODE -ne 0) { throw "Signing failed with exit code $LASTEXITCODE" }
}

# ---------- program and server ----------
$desktopProject = Join-Path $root 'src\Apex.SolePOS.Desktop\Apex.SolePOS.Desktop.csproj'
$publishDir = Join-Path $root 'artifacts\publish\desktop'
$serverDir = Join-Path $root 'artifacts\publish\server'
foreach ($item in @(@($desktopProject, $publishDir), @((Join-Path $root 'src\Apex.SolePOS.Api\Apex.SolePOS.Api.csproj'), $serverDir))) {
    if ($InstallerOnly) {
        if (-not (Test-Path $item[1])) { throw "Not published yet: $($item[1])" }
        continue
    }
    if (Test-Path $item[1]) { Remove-Item -Recurse -Force $item[1] }
    dotnet publish $item[0] -c $Configuration -r win-x64 --self-contained true -p:PublishReadyToRun=true -p:DebugType=None "-p:ApexBrand=$Brand" -o $item[1]
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }
    Write-Host "Published to $($item[1])"
}
# The server's settings are written by Install-ApexServer.ps1; the development settings are not shipped.
Remove-Item (Join-Path $serverDir 'appsettings.Development.json') -ErrorAction SilentlyContinue
if ($signTool -and -not $InstallerOnly) {
    Invoke-Signing @(Get-ChildItem $publishDir, $serverDir -File | Where-Object { $_.Name -like '*SolePOS*' -and $_.Extension -in '.exe', '.dll' } | ForEach-Object FullName)
}
if ($SkipInstaller) { return }

# ---------- manuals ----------
$version = (dotnet msbuild $desktopProject -getProperty:Version).Trim()
$manuals = Join-Path $root 'artifacts\manuals'
pwsh -NoProfile -File (Join-Path $PSScriptRoot 'New-Manuals.ps1') -Output $manuals -Brand $Brand -Version $version
if ($LASTEXITCODE -ne 0) { throw 'The PDF manuals could not be made.' }

# ---------- installer ----------
$release = Join-Path $root 'release'
$setupName = "$($brandInfo.installer.fileName).exe"
New-Item -ItemType Directory -Force $release | Out-Null
# Files of an earlier release must not be mistaken for this one.
Get-ChildItem $release -File | Where-Object { $_.Extension -in '.exe', '.txt', '.pdf', '.apexupdate' } | Remove-Item -Force

$include = Join-Path $root 'artifacts\migrations.iss'
& (Join-Path $PSScriptRoot 'New-MigrationsInclude.ps1') -Migrations (Join-Path $root 'src\Apex.SolePOS.Persistence\Migrations') -Output $include
$brandIcon = (dotnet msbuild $desktopProject "-p:ApexBrand=$Brand" -getProperty:BrandIcon).Trim()
$images = [IO.Path]::GetFullPath((Join-Path $brandFolder $brandInfo.installer.images))
$arguments = @("/DBrandAppName=$($brandInfo.applicationName)", "/DBrandAppId={{$($brandInfo.installer.appId.Trim('{', '}'))}",
    "/DBrandFileName=$($brandInfo.installer.fileName)", "/DBrandLogoBackground=$($brandInfo.installer.logoBackground)",
    "/DAppVersion=$version", "/DBrandIcon=$brandIcon", "/DBrandImages=$images", "/DDesktopDir=$publishDir", "/DServerDir=$serverDir",
    "/DManualsDir=$manuals", "/DMigrationsInclude=$include", "/DOutputDir=$release")
if ($signTool) {
    $arguments += '/DSignToolName=apex'
    $arguments += "/Sapex=`$q$signTool`$q sign /sha1 $CertificateThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 `$f"
}
& $iscc /Qp @arguments (Join-Path $root 'installer\ApexSolePOS.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed with exit code $LASTEXITCODE" }
$setup = Join-Path $release $setupName

if ($UpdateKey) {
    $signArgs = @('sign-update', '--key', $UpdateKey, '--package', $setup, '--brand', $brandInfo.id, '--version', $version,
        '--minimum', $MinimumVersion, '--migrations', (Join-Path $root 'src\Apex.SolePOS.Persistence\Migrations'), '--notes', $ReleaseNotes)
    # Where the brand pack says the setup file is put; -PackageUrl overrules it.
    if (-not $PackageUrl -and $brandInfo.updates.packageUrl) { $PackageUrl = $brandInfo.updates.packageUrl.Replace('{version}', $version).Replace('{file}', $setupName) }
    if ($PackageUrl) { $signArgs += @('--url', $PackageUrl) }
    dotnet run --project (Join-Path $root 'tools\Apex.SolePOS.LicenseGenerator') -- @signArgs
    if ($LASTEXITCODE -ne 0) { throw "Signing the update failed with exit code $LASTEXITCODE" }
    # The program reads the description under a name that never changes.
    Copy-Item ([IO.Path]::ChangeExtension($setup, '.apexupdate')) (Join-Path $release 'latest.apexupdate')
}

# ---------- documents and checksums ----------
Copy-Item (Join-Path $manuals '*.pdf') $release
# What Windows itself says about the finished files, never an assumption.
$signatures = @($setup, (Join-Path $publishDir 'ApexSolePOS.exe')) | ForEach-Object { Get-AuthenticodeSignature $_ }
$signed = @($signatures | Where-Object Status -ne 'Valid').Count -eq 0
$signingText = if ($signed) { "The setup file and the program are digitally signed by: $($signatures[0].SignerCertificate.Subject)" }
else { "The setup file and the program are NOT digitally signed (no code-signing certificate was available). Windows SmartScreen`r`ncan therefore show ""Windows protected your PC"" / ""Unknown publisher"". Compare the file's SHA-256 with SHA256SUMS.txt first." }
$notes = [IO.File]::ReadAllText((Join-Path $root 'installer\ReleaseNotes.txt')).Replace('{application}', $brandInfo.applicationName).Replace('{version}', $version).Replace('{setup}', $setupName).Replace('{signing}', $signingText)
[IO.File]::WriteAllText((Join-Path $release 'ReleaseNotes.txt'), ($notes -replace "`r?`n", "`r`n"), (New-Object Text.UTF8Encoding $true))
$sums = Get-ChildItem $release -File | Sort-Object Name | ForEach-Object { "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)" }
[IO.File]::WriteAllText((Join-Path $release 'SHA256SUMS.txt'), (($sums -join "`n") + "`n"))
Write-Host "Release $version in ${release}:"
Get-ChildItem $release -File | ForEach-Object { Write-Host ("  {0,-45} {1,12:N0} bytes" -f $_.Name, $_.Length) }
if (-not $signed) { Write-Warning 'The files are not digitally signed (no code-signing certificate).' }
