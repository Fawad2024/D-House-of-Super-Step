<#
.SYNOPSIS
  Writes the list of database steps this version knows as a small Inno Setup include. Setup uses it to refuse data that
  was already used with a newer version, before it replaces any file.
#>
param([Parameter(Mandatory)] [string]$Migrations, [Parameter(Mandatory)] [string]$Output)
$ErrorActionPreference = 'Stop'
$ids = Get-ChildItem $Migrations -Filter '*.cs' | ForEach-Object BaseName | Where-Object { $_ -match '^\d{14}_\w+$' } | Sort-Object
if (-not $ids) { throw "No migrations found in $Migrations" }
$lines = @("function KnownMigrations: String;", 'begin', "  Result := '''none''';") + ($ids | ForEach-Object { "  Result := Result + ',''$_''';" }) + 'end;'
New-Item -ItemType Directory -Force (Split-Path -Parent $Output) | Out-Null
[IO.File]::WriteAllText($Output, (($lines -join "`r`n") + "`r`n"))
