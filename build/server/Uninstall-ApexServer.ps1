<#
.SYNOPSIS
  Removes the Apex SolePOS shop server from this computer: the Windows service, its firewall rule and its program files.
  Run by the uninstaller. The shop's data is NOT deleted: the PostgreSQL database, the data folder with the backups and
  logs, the certificate, and the settings files (so that installing again continues with the same database) stay.
#>
$ErrorActionPreference = 'Stop'
$serviceName = 'ApexSolePOSServer'
$service = Get-CimInstance Win32_Service -Filter "Name='$serviceName'"
if (-not $service) { return }
$folder = Split-Path -Parent ($service.PathName.Trim('"'))
if (-not (Test-Path (Join-Path $folder 'Apex.SolePOS.Api.exe'))) { throw "Not the shop server's folder: $folder" }

Stop-Service $serviceName -Force
& sc.exe delete $serviceName | Out-Null
Remove-NetFirewallRule -Name $serviceName -ErrorAction SilentlyContinue
Get-ChildItem $folder | Where-Object Name -notin 'appsettings.json', 'appsettings.Production.json' | Remove-Item -Recurse -Force
