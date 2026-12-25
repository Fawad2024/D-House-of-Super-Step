#requires -Version 7
<#
.SYNOPSIS
  Makes the PDF manuals of a release from the Markdown guides in docs\, with the brand's logo on the first page.
  Uses PowerShell 7's own Markdown reader and Microsoft Edge (or Chrome) without a window; no other tool is needed.
#>
param([Parameter(Mandatory)] [string]$Output, [string]$Brand = 'd-house-of-super-steps', [string]$Version = '1.0.0')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$brandInfo = Get-Content (Join-Path $root "Brands\$Brand\brand.json") -Raw | ConvertFrom-Json
$logo = (dotnet msbuild (Join-Path $root 'src\Apex.SolePOS.Desktop\Apex.SolePOS.Desktop.csproj') "-p:ApexBrand=$Brand" -getProperty:BrandLogo).Trim()
$browser = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe",
    "$env:ProgramFiles\Google\Chrome\Application\chrome.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $browser) { throw 'Microsoft Edge or Google Chrome is needed to make the PDF manuals.' }
$logoData = [Convert]::ToBase64String([IO.File]::ReadAllBytes($logo))
$app = [Net.WebUtility]::HtmlEncode($brandInfo.applicationName)
$Output = [IO.Path]::GetFullPath($Output, (Get-Location).Path)
$work = Join-Path $Output 'work'
New-Item -ItemType Directory -Force $work | Out-Null

$style = @'
@page { size: A4; margin: 20mm 18mm 20mm 18mm; @bottom-left { content: "FOOTER"; font: 8pt "Segoe UI"; color: #5b635f; } @bottom-right { content: counter(page) " / " counter(pages); font: 8pt "Segoe UI"; color: #5b635f; } }
@page :first { margin: 0; @bottom-left { content: none; } @bottom-right { content: none; } }
* { box-sizing: border-box; }
body { font: 10.5pt/1.5 "Segoe UI", sans-serif; color: #202624; margin: 0; }
.cover { height: 296mm; background: LOGOBACK; color: #fff; text-align: center; padding-top: 62mm; break-after: page; -webkit-print-color-adjust: exact; }
.cover img { width: 78mm; } .cover h1 { font-size: 30pt; margin: 12mm 0 2mm; color: #fff; } .cover p { margin: 1mm; color: #c8c8c8; font-size: 12pt; } .cover .maker { margin-top: 34mm; font-size: 10pt; }
h2 { font-size: 16pt; color: #103c30; border-bottom: 1.5pt solid #103c30; padding-bottom: 1mm; margin: 9mm 0 3mm; break-after: avoid; }
h3 { font-size: 12pt; color: #103c30; margin: 6mm 0 2mm; break-after: avoid; }
p, ul, ol { margin: 0 0 3mm; } li { margin-bottom: 1mm; } p, li { orphans: 3; widows: 3; } li:has(.tick) { list-style: none; margin-left: -5mm; } .tick { font: 12pt "Segoe UI Symbol"; margin-right: 1.5mm; }
table { border-collapse: collapse; width: 100%; margin: 2mm 0 4mm; font-size: 9.5pt; } th { background: #103c30; color: #fff; text-align: left; -webkit-print-color-adjust: exact; }
th, td { border: .5pt solid #b9c0bc; padding: 1.5mm 2mm; vertical-align: top; } tr { break-inside: avoid; }
code { font: 9pt Consolas, monospace; background: #eef1ef; padding: 0 1mm; overflow-wrap: anywhere; -webkit-print-color-adjust: exact; }
pre { background: #eef1ef; padding: 3mm; white-space: pre-wrap; break-inside: avoid; -webkit-print-color-adjust: exact; } pre code { padding: 0; }
a { color: #103c30; text-decoration: none; } .toc { break-after: page; } .toc li { list-style: none; margin: 1.2mm 0; } .toc ul { padding: 0; }
'@

$setup = "$($brandInfo.installer.fileName).exe"
foreach ($manual in @(
        @('QuickStartGuide', 'docs\manuals\QUICK_START.md', 'Quick Start Guide', $false),
        @('UserManual', 'docs\USER_GUIDE.md', 'User Manual', $true),
        @('AdministratorManual', 'docs\manuals\ADMINISTRATOR.md', 'Administrator Manual', $true),
        @('BackupRecoveryGuide', 'docs\RECOVERY.md', 'Backup and Recovery Guide', $false),
        @('HardwareGuide', 'docs\HARDWARE_COMPATIBILITY.md', 'Hardware Compatibility Guide', $false),
        @('KnownLimitations', 'docs\KNOWN_LIMITATIONS.md', 'Known Limitations', $false),
        @('AcceptanceChecklist', 'docs\CUSTOMER_ACCEPTANCE_CHECKLIST.md', 'Customer Acceptance Checklist', $false))) {
    $name, $source, $title, $withContents = $manual
    $markdown = (Get-Content (Join-Path $root $source) -Raw).Replace('{version}', $Version).Replace('{setup}', $setup)
    $html = ($markdown | ConvertFrom-Markdown).Html -replace '(?s)<h1.*?</h1>', '' # the cover has the title
    $html = $html -replace '<input[^>]*type="checkbox"[^>]*>', '<b class="tick">&#9744;</b>' # a box to tick with a pen
    $html = $html -replace '(?s)<a href="[^":#]*\.md[^"]*">(.*?)</a>', '<em>$1</em>' # other guides cannot be opened from a PDF
    $contents = ''
    if ($withContents) {
        $items = [regex]::Matches($html, '(?s)<h2 id="([^"]*)">(.*?)</h2>') | ForEach-Object { "<li><a href=""#$($_.Groups[1].Value)"">$($_.Groups[2].Value)</a></li>" }
        $contents = "<div class=""toc""><h2>Contents</h2><ul>$($items -join '')</ul></div>"
    }
    $css = $style.Replace('FOOTER', "$($brandInfo.applicationName) - $title").Replace('LOGOBACK', $brandInfo.installer.logoBackground)
    $page = "<!DOCTYPE html><html lang=""en""><head><meta charset=""utf-8""><title>$app - $title</title><style>$css</style></head><body>" +
        "<div class=""cover""><img src=""data:image/jpeg;base64,$logoData"" alt=""""><h1>$title</h1><p>$app</p><p>Version $Version</p>" +
        "<p class=""maker"">Apex SolePOS engine by Apex Integrated Services (Pvt.) Ltd.<br>Software support: WhatsApp 0371 2218055</p></div>$contents$html</body></html>"
    $file = Join-Path $work "$name.html"
    $pdf = Join-Path $Output "$name.pdf"
    [IO.File]::WriteAllText($file, $page)
    if (Test-Path $pdf) { Remove-Item $pdf }
    $process = Start-Process $browser -PassThru -WindowStyle Hidden -ArgumentList @('--headless=new', '--disable-gpu', '--no-first-run', '--no-pdf-header-footer',
        "--user-data-dir=""$(Join-Path $work 'browser')""", "--print-to-pdf=""$pdf""", """$([Uri]::new($file).AbsoluteUri)""")
    if (-not $process.WaitForExit(60000)) { $process.Kill($true); throw "$name.pdf took too long." }
    if (-not (Test-Path $pdf) -or (Get-Item $pdf).Length -lt 10000) { throw "$name.pdf was not made." }
    Write-Host "  $name.pdf"
}
Remove-Item -Recurse -Force $work
