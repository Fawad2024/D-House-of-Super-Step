<#
.SYNOPSIS
  Installs or upgrades the Apex SolePOS shop server (the API) as a Windows service on the shop's server computer.

.DESCRIPTION
  Network mode only; a standalone shop PC needs none of this. Needs administrator rights (it asks Windows for them),
  after PostgreSQL is installed and create-database.sql (beside this script) has been run once. The setup program puts
  this script in "C:\Program Files\Apex\SolePOS\Server"; the Start menu entry "Set up the shop server" runs it.

  First installation:
    1. Copies the server program to its own folder.
    2. Creates the Windows service "Apex SolePOS Server" (virtual account NT SERVICE\ApexSolePOSServer, automatic
       start, restart after a failure).
    3. Creates a self-signed https certificate for the server name if you do not give one, and prints its
       fingerprint: compare it on each counter when it connects for the first time.
    4. Writes appsettings.json, asks for the password of the database login apex_api (typed, never stored in this
       script) and writes the connection to appsettings.Production.json, readable only by Administrators, SYSTEM and
       the service.
    5. Opens the port in the firewall on private and domain networks only.

  Upgrade (the service exists): stops the service, makes a pg_dump backup (folder "Backups\Before update" in the data
  folder; without a backup nothing is changed), keeps the previous program in "<folder>.previous", copies the new one
  and starts it. Certificate, port, password and data folder stay as they are. If the new version does not answer, the
  script says how to go back.

  Nothing here is run by the build or by the tests.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File Install-ApexServer.ps1 -ServerName shop-server
#>
[CmdletBinding()]
param(
    [string]$ServerName = $env:COMPUTERNAME.ToLowerInvariant(),
    [int]$Port = 5443,
    [string]$InstallDir = "$env:ProgramFiles\Apex\SolePOS Server",
    [string]$DataRoot = "$env:ProgramData\Apex\SolePOS Server",
    [string]$DatabaseHost = 'localhost',
    [string]$DatabaseName = 'apexsolepos',
    [string]$CertificateThumbprint
)
$ErrorActionPreference = 'Stop'
$serviceName = 'ApexSolePOSServer'
$serviceAccount = "NT SERVICE\$serviceName"
$exeName = 'Apex.SolePOS.Api.exe'

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    # Started from the Start menu: ask Windows for administrator rights with the same settings.
    $again = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-NoExit', '-File', "`"$PSCommandPath`"")
    foreach ($name in $PSBoundParameters.Keys) { $again += "-$name"; $again += "`"$($PSBoundParameters[$name])`"" }
    Start-Process powershell.exe -Verb RunAs -ArgumentList $again
    return
}

# The server program: beside this script (installed by setup) or built from the source (publish.ps1).
$published = @((Join-Path $PSScriptRoot 'Program'), (Join-Path $PSScriptRoot '..\..\artifacts\publish\server')) |
    Where-Object { Test-Path (Join-Path $_ $exeName) } | Select-Object -First 1
if (-not $published) { throw 'The server program was not found. Run setup again and choose "Shop server", or run: powershell -File build\publish.ps1 -SkipInstaller' }

function Invoke-Tool([string]$Program, [string[]]$Arguments) {
    & $Program @Arguments | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "$Program failed with exit code $LASTEXITCODE." }
}
function Read-Json([string]$Path) { Get-Content $Path -Raw -Encoding UTF8 | ConvertFrom-Json }
function Write-Json($Value, [string]$Path) {
    # Without a byte-order mark, in every PowerShell version.
    [IO.File]::WriteAllText($Path, ($Value | ConvertTo-Json -Depth 8), (New-Object Text.UTF8Encoding $false))
}
function Copy-Program {
    # Settings already on this server are never replaced.
    Get-ChildItem $published | Where-Object { $_.Name -ne 'appsettings.Production.json' -and
        -not ($_.Name -eq 'appsettings.json' -and (Test-Path (Join-Path $InstallDir 'appsettings.json'))) } |
        Copy-Item -Destination $InstallDir -Recurse -Force
}
function Find-PgDump {
    Get-ChildItem "$env:ProgramFiles\PostgreSQL\*\bin\pg_dump.exe" -ErrorAction SilentlyContinue |
        Sort-Object { $_.Directory.Parent.Name -as [int] } -Descending | Select-Object -First 1 -ExpandProperty FullName
}

$service = Get-CimInstance Win32_Service -Filter "Name='$serviceName'"
if ($service) {
    # ---------- upgrade ----------
    $InstallDir = Split-Path -Parent ($service.PathName.Trim('"'))
    $settings = Read-Json (Join-Path $InstallDir 'appsettings.json')
    $DataRoot = $settings.Storage.DataRoot
    $Port = ([Uri]($settings.Kestrel.Endpoints.Https.Url -replace '0\.0\.0\.0|\[::\]|\*|\+', 'localhost')).Port
    $previous = "$InstallDir.previous"
    Stop-Service $serviceName
    try {
        # The backup first: without it nothing is changed.
        $pgDump = if ($settings.Database.PgDumpPath -and (Test-Path $settings.Database.PgDumpPath)) { $settings.Database.PgDumpPath } else { Find-PgDump }
        if (-not $pgDump) { throw 'pg_dump.exe was not found, so no backup can be made.' }
        $connection = New-Object System.Data.Common.DbConnectionStringBuilder
        $connection.set_ConnectionString((Read-Json (Join-Path $InstallDir 'appsettings.Production.json')).ConnectionStrings.Apex)
        $folder = Join-Path $DataRoot 'Backups\Before update'
        New-Item -ItemType Directory -Force $folder | Out-Null
        $dump = Join-Path $folder ("before-update-{0:yyyyMMdd-HHmmss}.pgdump" -f (Get-Date))
        $databasePort = if ($connection.ContainsKey('Port')) { [string]$connection['Port'] } else { '5432' }
        $env:PGPASSWORD = [string]$connection['Password']
        try {
            Invoke-Tool $pgDump @('--format=custom', '--no-password', "--host=$($connection['Host'])", "--port=$databasePort",
                "--username=$($connection['Username'])", "--dbname=$($connection['Database'])", "--file=$dump")
        }
        finally { Remove-Item Env:PGPASSWORD }
        if ((Get-Item $dump).Length -lt 1) { throw 'The backup is empty.' }
        Write-Host "Backup: $dump"

        if (Test-Path $previous) { Remove-Item -Recurse -Force $previous }
        Copy-Item $InstallDir $previous -Recurse
        # The copy holds the database password too: the same people may read it.
        Get-Acl (Join-Path $InstallDir 'appsettings.Production.json') | Set-Acl (Join-Path $previous 'appsettings.Production.json')
    }
    catch {
        Start-Service $serviceName
        throw "The server was not upgraded and runs with the version it had. Reason: $($_.Exception.Message)"
    }
    Copy-Program
}
else {
    # ---------- first installation ----------
    New-Item -ItemType Directory -Force $InstallDir, $DataRoot | Out-Null
    Copy-Program

    # The service first: its account does not exist before, and the permissions below are given to it.
    New-Service -Name $serviceName -DisplayName 'Apex SolePOS Server' -StartupType Automatic `
        -BinaryPathName "`"$(Join-Path $InstallDir $exeName)`"" `
        -Description 'Shop server for Apex SolePOS counters: central database access, sign-in and backups.' | Out-Null
    Invoke-Tool sc.exe @('config', $serviceName, 'obj=', $serviceAccount)
    Invoke-Tool sc.exe @('failure', $serviceName, 'reset=', '86400', 'actions=', 'restart/60000/restart/60000/restart/300000')
    Invoke-Tool icacls.exe @($DataRoot, '/grant', "${serviceAccount}:(OI)(CI)M")

    if (-not $CertificateThumbprint) {
        $CertificateThumbprint = (New-SelfSignedCertificate -DnsName $ServerName, 'localhost' -CertStoreLocation Cert:\LocalMachine\My `
            -FriendlyName 'Apex SolePOS Server' -NotAfter (Get-Date).AddYears(5) -KeyExportPolicy NonExportable).Thumbprint
    }
    $certificate = Get-Item "Cert:\LocalMachine\My\$CertificateThumbprint"
    # The service reads the private key through its virtual account.
    $keyFile = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($certificate).Key.UniqueName
    $keyPath = @("$env:ProgramData\Microsoft\Crypto\Keys\$keyFile", "$env:ProgramData\Microsoft\Crypto\RSA\MachineKeys\$keyFile") |
        Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $keyPath) { throw 'The private key file of the certificate was not found.' }
    Invoke-Tool icacls.exe @($keyPath, '/grant', "${serviceAccount}:R")

    $settings = Read-Json (Join-Path $PSScriptRoot 'appsettings.Server.json')
    $settings.Kestrel.Endpoints.Https.Url = "https://0.0.0.0:$Port"
    $settings.Kestrel.Endpoints.Https.Certificate.Subject = $certificate.GetNameInfo('SimpleName', $false)
    $settings.Storage.DataRoot = $DataRoot
    # Central backups use PostgreSQL's own pg_dump (the newest installed version; PostgreSQL does not put it on the PATH).
    $pgDump = Find-PgDump
    if ($pgDump) { $settings.Database.PgDumpPath = $pgDump }
    else { Write-Warning 'pg_dump.exe was not found: set Database:PgDumpPath in appsettings.json, or central backups will fail.' }
    Write-Json $settings (Join-Path $InstallDir 'appsettings.json')

    # The database login's password: typed here, written only to a file the service and administrators can read.
    # The file is protected before the password is written into it.
    $secrets = Join-Path $InstallDir 'appsettings.Production.json'
    if (-not (Test-Path $secrets)) {
        $credential = New-Object Management.Automation.PSCredential 'apex_api', (Read-Host 'Password of the database login apex_api (as set in create-database.sql)' -AsSecureString)
        $connection = New-Object System.Data.Common.DbConnectionStringBuilder
        $connection['Host'] = $DatabaseHost
        $connection['Database'] = $DatabaseName
        $connection['Username'] = 'apex_api'
        $connection['Password'] = $credential.GetNetworkCredential().Password
        $connection['SSL Mode'] = if ($DatabaseHost -in 'localhost', '127.0.0.1', '::1') { 'Prefer' } else { 'Require' }
        [IO.File]::WriteAllText($secrets, '{}')
        Invoke-Tool icacls.exe @($secrets, '/inheritance:r', '/grant:r', '*S-1-5-32-544:F', '*S-1-5-18:F', "${serviceAccount}:R")
        Write-Json @{ ConnectionStrings = @{ Apex = $connection.ConnectionString } } $secrets
    }
    else { Invoke-Tool icacls.exe @($secrets, '/inheritance:r', '/grant:r', '*S-1-5-32-544:F', '*S-1-5-18:F', "${serviceAccount}:R") }

    # Firewall: the port on private and domain networks only (never public networks).
    if (-not (Get-NetFirewallRule -Name $serviceName -ErrorAction SilentlyContinue)) {
        New-NetFirewallRule -Name $serviceName -DisplayName 'Apex SolePOS Server' -Direction Inbound -Protocol TCP -LocalPort $Port `
            -Profile Domain, Private -Action Allow | Out-Null
    }
}

Start-Service $serviceName
# Upgrading the database can take a while: wait until the port answers.
$answers = $false
for ($i = 0; $i -lt 60 -and -not $answers; $i++) {
    Start-Sleep -Seconds 2
    $client = New-Object Net.Sockets.TcpClient
    try { $client.Connect('localhost', $Port); $answers = $true } catch { } finally { $client.Dispose() }
}
if (-not $answers) {
    Write-Warning "The server does not answer on port $Port. Its messages are in $(Join-Path $DataRoot 'Logs')."
    if ($service) {
        Write-Warning "To go back: stop the service, copy '$previous' over '$InstallDir', and if the database was already upgraded restore '$dump' with pg_restore (Backup and Recovery Guide). Contact support first."
    }
    return
}

$subject = (Read-Json (Join-Path $InstallDir 'appsettings.json')).Kestrel.Endpoints.Https.Certificate.Subject
$certificate = Get-ChildItem Cert:\LocalMachine\My | Where-Object { $_.GetNameInfo('SimpleName', $false) -eq $subject } |
    Sort-Object NotAfter -Descending | Select-Object -First 1
Write-Host ''
Write-Host "Apex SolePOS Server is running at https://${subject}:$Port"
Write-Host 'On each counter: sign-in window > Server connection > Counter of the shop server, then Test connection.'
if ($certificate) {
    $sha256 = [Security.Cryptography.SHA256]::Create()
    $fingerprint = [BitConverter]::ToString($sha256.ComputeHash($certificate.RawData)) -replace '-', ''
    Write-Host 'Certificate fingerprint to compare on the counters:'
    Write-Host "  $fingerprint"
}
