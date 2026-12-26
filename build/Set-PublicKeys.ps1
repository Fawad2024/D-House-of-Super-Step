<#
.SYNOPSIS
  Puts new public keys into the program, in place of the present ones: one for licences, one for updates.
.DESCRIPTION
  Make the keys first with the licence generator (new-key), outside the project folder. Only the public files are read here;
  private keys are refused. Licences and updates signed with the replaced keys are no longer accepted by the new program.
.EXAMPLE
  pwsh -File build\Set-PublicKeys.ps1 -LicenseKey D:\ApexKeys\apex-2026-2.public.pem -UpdateKey D:\ApexKeys\apex-updates-2026-2.public.pem
#>
param([Parameter(Mandatory)] [string]$LicenseKey, [Parameter(Mandatory)] [string]$UpdateKey)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function Read-Key([string]$Path) {
    if (-not $Path.EndsWith('.public.pem')) { throw "Give the public key file (its name ends with .public.pem), not $Path" }
    $pem = [IO.File]::ReadAllText((Resolve-Path $Path)).Trim()
    if ($pem -match 'PRIVATE' -or $pem -notmatch '(?s)^-----BEGIN PUBLIC KEY-----\s+([A-Za-z0-9+/=\s]+)-----END PUBLIC KEY-----$') { throw "$Path does not hold a public key." }
    [pscustomobject]@{ Id = [IO.Path]::GetFileName($Path) -replace '\.public\.pem$', ''; Lines = $pem -split '\r?\n' }
}
function Get-Replaced([string]$File, [string]$IdName, $Key) {
    $text = [IO.File]::ReadAllText($File)
    $line = if ($text.Contains("`r`n")) { "`r`n" } else { "`n" }
    $id = [regex]"(public const string $IdName = "")[^""]+("";)"
    $pem = [regex]'(?s)[ ]*-----BEGIN PUBLIC KEY-----.*?-----END PUBLIC KEY-----'
    if ($id.Matches($text).Count -ne 1 -or $pem.Matches($text).Count -ne 1) { throw "$File does not look as expected; nothing was changed." }
    $block = ($Key.Lines | ForEach-Object { '        ' + $_ }) -join $line
    $pem.Replace($id.Replace($text, "`${1}$($Key.Id)`${2}"), $block)
}

$license = Read-Key $LicenseKey
$update = Read-Key $UpdateKey
if ($license.Id -eq $update.Id -or ($license.Lines -join '') -eq ($update.Lines -join '')) { throw 'Licences and updates need two different keys.' }
$licenseFile = Join-Path $root 'src\Apex.SolePOS.Application\Licensing\LicensePublicKeys.cs'
$updateFile = Join-Path $root 'src\Apex.SolePOS.Application\Updates\UpdateManifest.cs'
$newLicense = Get-Replaced $licenseFile 'Apex2026Id' $license
$newUpdate = Get-Replaced $updateFile 'Updates2026Id' $update
[IO.File]::WriteAllText($licenseFile, $newLicense)
[IO.File]::WriteAllText($updateFile, $newUpdate)
Write-Host "The program now trusts $($license.Id) for licences and $($update.Id) for updates. Build and test it again."
