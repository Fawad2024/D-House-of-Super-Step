#requires -Version 7
<#
.SYNOPSIS
  Tests the installer on this computer without touching a real shop installation: builds a test copy with its own
  identity that needs no administrator rights and keeps program and data in one folder, then installs, upgrades,
  refuses, reinstalls and uninstalls it, and removes everything again.
.DESCRIPTION
  Run build\publish.ps1 first (it uses artifacts\publish and artifacts\manuals). What this cannot show, because the test
  copy has no administrator rights and this is not a clean Windows: C:\Program Files, the permissions of the data folder
  for other Windows users, the Windows permission question, SmartScreen, and the shop server's service.
.PARAMETER EarlierDatabase
  Optional: a database of an earlier version with some data. It is only read; a copy of it is upgraded.
#>
param([Parameter(Mandatory)] [string]$InnoSetup, [string]$EarlierDatabase, [string]$Brand = 'd-house-of-super-steps')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$test = Join-Path $root 'artifacts\installer-test'
$program = Join-Path $test 'Program'
$common = Join-Path $test 'ProgramData'
$dataRoot = Join-Path $common 'Apex\SolePOS'
$database = Join-Path $dataRoot 'Data\apexsolepos.db'
$brandInfo = Get-Content (Join-Path $root "Brands\$Brand\brand.json") -Raw | ConvertFrom-Json
$appId = '7E57A9E1-0000-4000-8000-A9E750107E57'
$appName = "$($brandInfo.applicationName) (installer test)"
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{$appId}_is1"
$group = Join-Path ([Environment]::GetFolderPath('Programs')) $appName
$desktopLink = Join-Path ([Environment]::GetFolderPath('Desktop')) "$appName.lnk"
$script:failed = 0

function Check([string]$What, [bool]$Passed) {
    Write-Host ("{0}  {1}" -f ($Passed ? 'pass' : 'FAIL'), $What)
    if (-not $Passed) { $script:failed++ }
}
function Invoke-Setup([string]$Version, [string]$Log, [string[]]$More = @()) {
    $arguments = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$test\$Log.log`"") + $More
    (Start-Process (Join-Path $test "setup-$Version.exe") -ArgumentList $arguments -PassThru -Wait).ExitCode
}
function Get-SetupLog([string]$Log) { Get-Content "$test\$Log.log" -Raw }
function Invoke-Uninstall([string]$Log) {
    (Start-Process (Join-Path $program 'unins000.exe') -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$test\$Log.log`"" -PassThru -Wait).ExitCode
}
function Get-Hash([string]$Path) { (Get-FileHash $Path -Algorithm SHA256).Hash }
function Invoke-Program([string]$Argument) { (Start-Process (Join-Path $program 'ApexSolePOS.exe') -ArgumentList $Argument -PassThru -Wait).ExitCode }

if (Test-Path $uninstallKey) { throw "An earlier test copy is still installed; uninstall '$appName' first." }
if (Test-Path $test) { Remove-Item -Recurse -Force $test }
New-Item -ItemType Directory -Force $test | Out-Null

# ---------- the test setups: the same script and files, two versions ----------
$desktop = Join-Path $root 'artifacts\publish\desktop'
$settings = Join-Path $test 'appsettings.json'
$json = Get-Content (Join-Path $desktop 'appsettings.json') -Raw | ConvertFrom-Json
$json.Storage.DataRoot = $dataRoot
$json | ConvertTo-Json -Depth 5 | Set-Content $settings
$icon = (dotnet msbuild (Join-Path $root 'src\Apex.SolePOS.Desktop\Apex.SolePOS.Desktop.csproj') "-p:ApexBrand=$Brand" -getProperty:BrandIcon).Trim()
$images = [IO.Path]::GetFullPath((Join-Path $root "Brands\$Brand" $brandInfo.installer.images))
$compilers = foreach ($version in '1.0.0', '1.0.1') {
    $arguments = @('/Qp', "/DTestRoot=$test", "/DBrandAppName=$($brandInfo.applicationName)", "/DBrandAppId={{$appId}", "/DBrandFileName=setup-$version",
        "/DBrandLogoBackground=$($brandInfo.installer.logoBackground)", "/DAppVersion=$version", "/DBrandIcon=$icon", "/DBrandImages=$images",
        "/DDesktopDir=$desktop", "/DSettingsFile=$settings", "/DServerDir=$root\artifacts\publish\server", "/DManualsDir=$root\artifacts\manuals",
        "/DMigrationsInclude=$root\artifacts\migrations.iss", "/DOutputDir=$test", "$root\installer\ApexSolePOS.iss") | ForEach-Object { "`"$_`"" }
    Start-Process (Join-Path $InnoSetup 'ISCC.exe') -ArgumentList $arguments -PassThru -WindowStyle Hidden -RedirectStandardError "$test\compile-$version.txt"
}
$compilers | Wait-Process
if ($compilers.ExitCode -ne @(0, 0) -and ($compilers.ExitCode | Where-Object { $_ })) { Get-Content "$test\compile-*.txt"; throw 'The test setups could not be compiled.' }

try {
    # ---------- new installation ----------
    Check 'New installation ends with code 0' ((Invoke-Setup '1.0.0' 'install' '/TASKS=desktopicon') -eq 0)
    Check 'Program, manuals and agreement are there' ((Test-Path "$program\ApexSolePOS.exe") -and (Get-ChildItem "$program\Manuals\*.pdf").Count -eq 7 -and (Test-Path "$program\LicenseAgreement.txt"))
    Check 'The installed program starts and passes its check' ((Get-SetupLog 'install') -match 'Installation check ended with code 0')
    Check 'Data folders exist, apart from the program' ((Test-Path "$dataRoot\Data") -and (Test-Path "$dataRoot\Logs") -and (Test-Path "$dataRoot\Backups"))
    Check 'Start menu and desktop shortcuts' ((Test-Path "$group\$appName.lnk") -and (Test-Path $desktopLink))
    $entry = Get-ItemProperty $uninstallKey
    Check 'Installed apps shows name, version and publisher' ($entry.DisplayName -eq $appName -and $entry.DisplayVersion -eq '1.0.0' -and $entry.Publisher -eq 'Apex Integrated Services (Pvt.) Ltd.')
    Check 'Standalone PC is the default' ((Get-Content "$program\installation.json" -Raw) -match '"Standalone"')
    Check 'No server files on a standalone PC' (-not (Test-Path "$program\Server"))

    # ---------- upgrade with data ----------
    if ($EarlierDatabase) { Copy-Item $EarlierDatabase $database } else { Check 'The program makes its database' ((Invoke-Program '--scheduled-backup') -eq 0) }
    $before = Get-Hash $database
    Set-Content "$dataRoot\Data\keep-me.txt" 'a file of the shop'
    Check 'Upgrade ends with code 0' ((Invoke-Setup '1.0.1' 'upgrade' '/RELAUNCH=1') -eq 0)
    Check 'The program opens again after an update, and only then' ((Get-SetupLog 'upgrade') -match 'The program was opened again' -and (Get-SetupLog 'install') -notmatch 'opened again')
    Check 'The version is now 1.0.1' ((Get-ItemProperty $uninstallKey).DisplayVersion -eq '1.0.1')
    $copy = Get-ChildItem "$dataRoot\Data\UpgradeBackups\before-setup-1.0.1-*.db"
    Check 'Setup made a backup first' ($copy.Count -eq 1)
    Check 'The backup was checked (no damage, no unknown steps)' ((Get-SetupLog 'upgrade') -match 'problems 0, steps of a newer version 0 ')
    Check 'Setup did not change the data' ((Get-Hash $database) -eq $before)
    Check 'Settings are kept' ((Get-Hash "$program\appsettings.json") -eq (Get-Hash $settings))
    Check 'The program upgrades the data at its next start' ((Invoke-Program '--scheduled-backup') -eq 0)
    Copy-Item $database "$test\after-upgrade.db"

    # ---------- refusals: nothing may change ----------
    $before = Get-Hash $database
    Check 'An older setup is refused' ((Invoke-Setup '1.0.0' 'downgrade') -ne 0 -and (Get-ItemProperty $uninstallKey).DisplayVersion -eq '1.0.1')

    $program1 = (Get-Item "$program\installation.json").LastWriteTimeUtc
    $mutex = [Threading.Mutex]::new($true, 'Local\ApexSolePOS.Desktop.SingleInstance')
    $refused = Invoke-Setup '1.0.1' 'open'
    $mutex.ReleaseMutex(); $mutex.Dispose()
    Check 'Refused while the program is open' ($refused -ne 0 -and (Get-Item "$program\installation.json").LastWriteTimeUtc -eq $program1)
    Check 'The data is unchanged after both' ((Get-Hash $database) -eq $before)

    # A step from the future, written with the SQLite that comes with the program.
    # Loaded from a copy: setup must be able to replace the program's own files.
    $sqlite = Join-Path $test 'sqlite'
    New-Item -ItemType Directory $sqlite | Out-Null
    $parts = 'SQLitePCLRaw.core.dll', 'SQLitePCLRaw.provider.e_sqlite3.dll', 'SQLitePCLRaw.batteries_v2.dll', 'Microsoft.Data.Sqlite.dll', 'e_sqlite3.dll'
    $parts | ForEach-Object { Copy-Item "$program\$_" $sqlite }
    Add-Type -Path ($parts[0..3] | ForEach-Object { "$sqlite\$_" })
    [void][Runtime.InteropServices.NativeLibrary]::Load("$sqlite\e_sqlite3.dll")
    [SQLitePCL.Batteries_V2]::Init()
    $connection = [Microsoft.Data.Sqlite.SqliteConnection]::new("Data Source=$test\newer.db;Pooling=False")
    Copy-Item $database "$test\newer.db"
    $connection.Open()
    $command = $connection.CreateCommand()
    $command.CommandText = "INSERT INTO __EFMigrationsHistory VALUES ('29990101000000_FromTheFuture', '10.0.0')"
    [void]$command.ExecuteNonQuery()
    $connection.Dispose()
    Copy-Item "$test\newer.db" $database -Force
    $before = Get-Hash $database
    Check 'Data of a newer version is refused before any file is replaced' ((Invoke-Setup '1.0.1' 'newer') -ne 0 -and
        (Get-SetupLog 'newer') -match 'steps of a newer version 1 ' -and (Get-Item "$program\installation.json").LastWriteTimeUtc -eq $program1 -and (Get-Hash $database) -eq $before)
    Copy-Item "$test\after-upgrade.db" $database -Force

    # ---------- uninstall keeps the data; installing again finds it ----------
    $before = Get-Hash $database
    Check 'Uninstall ends with code 0' ((Invoke-Uninstall 'uninstall') -eq 0)
    for ($i = 0; $i -lt 20 -and (Test-Path "$program\ApexSolePOS.exe"); $i++) { Start-Sleep -Milliseconds 500 }
    Check 'The program is gone' (-not (Test-Path "$program\ApexSolePOS.exe"))
    Check 'Shortcuts and the installed-apps entry are gone' (-not (Test-Path $group) -and -not (Test-Path $desktopLink) -and -not (Test-Path $uninstallKey))
    Check 'Database, backups and other files are kept unchanged' ((Get-Hash $database) -eq $before -and (Test-Path $copy.FullName) -and (Test-Path "$dataRoot\Data\keep-me.txt"))

    Check 'Installing again as shop server' ((Invoke-Setup '1.0.1' 'server' '/ROLE=Server', '/TASKS=') -eq 0)
    Check 'Server files and scripts are there; nothing was started' ((Test-Path "$program\Server\Program\Apex.SolePOS.Api.exe") -and (Test-Path "$program\Server\Install-ApexServer.ps1") -and
        (Get-Content "$program\installation.json" -Raw) -match '"Server"' -and -not (Test-Path $desktopLink))
    Check 'It found the kept data and made a backup' ((Get-ChildItem "$dataRoot\Data\UpgradeBackups\before-setup-1.0.1-*.db").Count -ge 2)
    Check 'The database password file is never shipped' (-not (Get-ChildItem $program -Recurse -Filter 'appsettings.Production.json'))
    Check 'Uninstall again' ((Invoke-Uninstall 'uninstall2') -eq 0)

    # ---------- data in the folder of earlier copies ----------
    # Uninstall kept the settings file because it names a data folder; without it the default folders are used.
    Check 'A settings file that names a data folder is kept' (Test-Path "$program\appsettings.json")
    Remove-Item "$program\appsettings.json"
    Rename-Item (Join-Path $common 'Apex') 'Apex-tested'
    New-Item -ItemType Directory -Force "$common\ApexSolePOS\Data" | Out-Null
    Copy-Item "$test\after-upgrade.db" "$common\ApexSolePOS\Data\apexsolepos.db"
    Check 'Data in the earlier folder is found' ((Invoke-Setup '1.0.1' 'earlier' '/ROLE=Client', '/TASKS=') -eq 0 -and
        (Get-ChildItem "$common\ApexSolePOS\Data\UpgradeBackups\before-setup-*.db").Count -eq 1)
    Check 'The counter choice is kept for the first start' ((Get-Content "$program\installation.json" -Raw) -match '"Client"')
}
finally {
    if (Test-Path "$program\unins000.exe") { [void](Invoke-Uninstall 'last') }
    for ($i = 0; $i -lt 20 -and (Test-Path $uninstallKey); $i++) { Start-Sleep -Milliseconds 500 }
    Check 'Nothing of the test is left in Windows' (-not (Test-Path $uninstallKey) -and -not (Test-Path $group) -and -not (Test-Path $desktopLink))
}
Write-Host "$script:failed check(s) failed. Logs: $test"
exit $script:failed
