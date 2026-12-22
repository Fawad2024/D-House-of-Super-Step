<#
.SYNOPSIS
  Installs the Apex SolePOS shop server (the API) as a Windows service on the shop's server computer.

.DESCRIPTION
  Network mode only; a standalone shop PC needs none of this. Run in an elevated PowerShell on the server computer,
  after PostgreSQL is installed and build\server\create-database.sql has been run once.

  What it does:
    1. Copies the published server (artifacts\publish\server) to the install folder.
    2. Writes appsettings.json from build\server\appsettings.Server.json with your port and certificate.
    3. Asks for the password of the database login apex_api (typed, never stored in this script) and writes the
       connection string to appsettings.Production.json, readable only by Administrators, SYSTEM and the service.
    4. Creates a self-signed https certificate for the server name if you do not give one, and prints its
       fingerprint: compare it on each counter when it connects for the first time.
    5. Creates the Windows service "Apex SolePOS Server" (virtual account NT SERVICE\ApexSolePOSServer, automatic
       start, restart after a failure) and a firewall rule for the port on private and domain networks only.

  Nothing here is run by the build or by the tests.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build\server\Install-ApexServer.ps1 -ServerName shop-server
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$ServerName,
    [int]$Port = 5443,
    [string]$InstallDir = "$env:ProgramFiles\Apex SolePOS Server",
    [string]$DataRoot = "$env:ProgramData\ApexSolePOS Server",
    [string]$DatabaseHost = 'localhost',
    [string]$DatabaseName = 'apexsolepos',
    [string]$CertificateThumbprint
)
$ErrorActionPreference = 'Stop'
$serviceName = 'ApexSolePOSServer'
$serviceAccount = "NT SERVICE\$serviceName"
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$published = Join-Path $root 'artifacts\publish\server'

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this script in PowerShell opened with "Run as administrator".'
}
if (-not (Test-Path (Join-Path $published 'Apex.SolePOS.Api.exe'))) {
    throw "The server is not published yet. Run: powershell -File build\publish.ps1 -Server"
}

# 1. Program files (an existing appsettings.Production.json is kept on upgrade).
if (Get-Service $serviceName -ErrorAction SilentlyContinue) { Stop-Service $serviceName }
New-Item -ItemType Directory -Force $InstallDir, $DataRoot | Out-Null
Get-ChildItem $published | Where-Object Name -ne 'appsettings.Production.json' | Copy-Item -Destination $InstallDir -Recurse -Force

# 2. https certificate: the one given, or a self-signed one for this server's name.
if (-not $CertificateThumbprint) {
    $certificate = New-SelfSignedCertificate -DnsName $ServerName, 'localhost' -CertStoreLocation Cert:\LocalMachine\My `
        -FriendlyName 'Apex SolePOS Server' -NotAfter (Get-Date).AddYears(5) -KeyExportPolicy NonExportable
    $CertificateThumbprint = $certificate.Thumbprint
}
$certificate = Get-Item "Cert:\LocalMachine\My\$CertificateThumbprint"
# The service reads the private key through its virtual account.
$keyFile = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($certificate).Key.UniqueName
$keyPath = Join-Path "$env:ProgramData\Microsoft\Crypto\Keys" $keyFile
if (-not (Test-Path $keyPath)) { $keyPath = Join-Path "$env:ProgramData\Microsoft\Crypto\RSA\MachineKeys" $keyFile }
icacls $keyPath /grant "${serviceAccount}:R" | Out-Null

$settings = Get-Content (Join-Path $PSScriptRoot 'appsettings.Server.json') -Raw | ConvertFrom-Json
$settings.Kestrel.Endpoints.Https.Url = "https://0.0.0.0:$Port"
$settings.Kestrel.Endpoints.Https.Certificate.Subject = $certificate.Subject -replace '^CN=', ''
$settings.Storage.DataRoot = $DataRoot
# Central backups use PostgreSQL's own pg_dump (the newest installed version; PostgreSQL does not put it on the PATH).
$pgDump = Get-ChildItem "$env:ProgramFiles\PostgreSQL\*\bin\pg_dump.exe" -ErrorAction SilentlyContinue |
    Sort-Object { $_.Directory.Parent.Name -as [int] } -Descending | Select-Object -First 1
if ($pgDump) { $settings.Database.PgDumpPath = $pgDump.FullName }
else { Write-Warning 'pg_dump.exe was not found: set Database:PgDumpPath in appsettings.json, or central backups will fail.' }
$settings | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $InstallDir 'appsettings.json') -Encoding UTF8

# 3. The database login's password: typed here, written only to a file the service and administrators can read.
$secrets = Join-Path $InstallDir 'appsettings.Production.json'
if (-not (Test-Path $secrets)) {
    $secure = Read-Host 'Password of the database login apex_api (as set in create-database.sql)' -AsSecureString
    $plain = [Runtime.InteropServices.Marshal]::PtrToStringUni([Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure))
    $sslMode = if ($DatabaseHost -in 'localhost', '127.0.0.1', '::1') { 'Prefer' } else { 'Require' }
    @{ ConnectionStrings = @{ Apex = "Host=$DatabaseHost;Database=$DatabaseName;Username=apex_api;Password=$plain;SSL Mode=$sslMode" } } |
        ConvertTo-Json | Set-Content $secrets -Encoding UTF8
    $plain = $null
}

# 4. The service and its folders.
if (-not (Get-Service $serviceName -ErrorAction SilentlyContinue)) {
    New-Service -Name $serviceName -DisplayName 'Apex SolePOS Server' -StartupType Automatic `
        -BinaryPathName "`"$(Join-Path $InstallDir 'Apex.SolePOS.Api.exe')`"" `
        -Description 'Shop server for Apex SolePOS counters: central database access, sign-in and backups.' | Out-Null
    sc.exe config $serviceName obj= $serviceAccount | Out-Null
    sc.exe failure $serviceName reset= 86400 actions= restart/60000/restart/60000/restart/300000 | Out-Null
}
icacls $secrets /inheritance:r /grant:r 'Administrators:F' 'SYSTEM:F' "${serviceAccount}:R" | Out-Null
icacls $DataRoot /grant "${serviceAccount}:(OI)(CI)M" | Out-Null

# 5. Firewall: the port on private and domain networks only (never public networks).
if (-not (Get-NetFirewallRule -Name $serviceName -ErrorAction SilentlyContinue)) {
    New-NetFirewallRule -Name $serviceName -DisplayName 'Apex SolePOS Server' -Direction Inbound -Protocol TCP -LocalPort $Port `
        -Profile Domain, Private -Action Allow | Out-Null
}

Start-Service $serviceName
$fingerprint = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($certificate.RawData))
Write-Host ''
Write-Host "Apex SolePOS Server is running at https://${ServerName}:$Port"
Write-Host 'On each counter: sign-in window > Server connection > Counter of the shop server, then Test connection.'
Write-Host "Certificate fingerprint to compare on the counters:"
Write-Host "  $fingerprint"
