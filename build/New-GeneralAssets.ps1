<#
.SYNOPSIS
  Draws the pictures of the general edition (Brands\apex-solepos): a plain shoe symbol that belongs to no shop.
.DESCRIPTION
  logo.jpg (shown and printed until the owner chooses the shop's own logo), app.ico, splash.png and the installer images.
  The logo of D House of Super Steps is not used or changed here (that is build\New-BrandAssets.ps1).
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$folder = Join-Path (Split-Path -Parent $PSScriptRoot) 'Brands\apex-solepos'
New-Item -ItemType Directory -Force (Join-Path $folder 'images') | Out-Null
$green = [System.Drawing.ColorTranslator]::FromHtml('#103C30')
$white = [System.Drawing.Color]::White

function New-Canvas([int]$w, [int]$h, [System.Drawing.Color]$back) {
    $bmp = [System.Drawing.Bitmap]::new($w, $h, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
    $g.Clear($back)
    return @($bmp, $g)
}

# The shoe, drawn on a 100 x 100 field that is placed at x, y with the given size.
function Draw-Shoe($g, [float]$x, [float]$y, [float]$size, [System.Drawing.Color]$ink, [System.Drawing.Color]$back) {
    $state = $g.Save()
    $g.TranslateTransform($x, $y)
    $g.ScaleTransform($size / 100, $size / 100)
    $brush = [System.Drawing.SolidBrush]::new($ink)
    $upper = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $upper.AddBezier(13, 30, 20, 37, 31, 36, 38, 26)
    $upper.AddBezier(38, 26, 46, 40, 56, 47, 69, 50)
    $upper.AddBezier(69, 50, 82, 53, 91, 57, 91, 67)
    $upper.AddLine(91, 67, 10, 67)
    $upper.AddBezier(10, 67, 9, 54, 10, 42, 13, 30)
    $upper.CloseFigure()
    $g.FillPath($brush, $upper)
    $sole = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $sole.AddArc(9, 71, 9, 9, 90, 180)
    $sole.AddArc(83, 71, 9, 9, 270, 180)
    $sole.CloseFigure()
    $g.FillPath($brush, $sole)
    if ($size -ge 28) {
        $pen = [System.Drawing.Pen]::new($back, 2.6)
        $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round; $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        $g.DrawLine($pen, 47, 34, 39, 43); $g.DrawLine($pen, 54, 40, 46, 49); $g.DrawLine($pen, 62, 45, 54, 54)
        $pen.Dispose()
    }
    $upper.Dispose(); $sole.Dispose(); $brush.Dispose()
    $g.Restore($state)
}

# 1. Logo ---------------------------------------------------------------------------------------------
$c = New-Canvas 1280 1280 $white
Draw-Shoe $c[1] 100 60 1080 $green $white
$c[1].Dispose()
$jpeg = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object MimeType -eq 'image/jpeg'
$quality = [System.Drawing.Imaging.EncoderParameters]::new(1)
$quality.Param[0] = [System.Drawing.Imaging.EncoderParameter]::new([System.Drawing.Imaging.Encoder]::Quality, [long]95)
$c[0].Save((Join-Path $folder 'logo.jpg'), $jpeg, $quality)
$c[0].Dispose()

# 2. Icon ---------------------------------------------------------------------------------------------
$frames = foreach ($size in 256, 64, 48, 40, 32, 24, 20, 16) {
    $c = New-Canvas $size $size ([System.Drawing.Color]::Transparent)
    $d = $size * 0.4; $e = $size - $d
    $tile = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $tile.AddArc(0, 0, $d, $d, 180, 90); $tile.AddArc($e, 0, $d, $d, 270, 90); $tile.AddArc($e, $e, $d, $d, 0, 90); $tile.AddArc(0, $e, $d, $d, 90, 90)
    $tile.CloseFigure()
    $brush = [System.Drawing.SolidBrush]::new($green)
    $c[1].FillPath($brush, $tile)
    Draw-Shoe $c[1] ($size * 0.09) ($size * 0.05) ($size * 0.82) $white $green
    $brush.Dispose(); $tile.Dispose(); $c[1].Dispose()
    $stream = [System.IO.MemoryStream]::new()
    $c[0].Save($stream, [System.Drawing.Imaging.ImageFormat]::Png); $c[0].Dispose()
    [pscustomobject]@{ Size = $size; Bytes = $stream.ToArray() }
}
$out = [System.IO.MemoryStream]::new(); $writer = [System.IO.BinaryWriter]::new($out)
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($f in $frames) {
    $dim = if ($f.Size -ge 256) { 0 } else { $f.Size }
    $writer.Write([byte]$dim); $writer.Write([byte]$dim); $writer.Write([byte]0); $writer.Write([byte]0); $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]([byte[]]$f.Bytes).Length); $writer.Write([uint32]$offset)
    $offset += ([byte[]]$f.Bytes).Length
}
foreach ($f in $frames) { $writer.Write([byte[]]$f.Bytes) }
$writer.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $folder 'app.ico'), $out.ToArray())

# 3. Splash screen ------------------------------------------------------------------------------------
$c = New-Canvas 480 440 $green
Draw-Shoe $c[1] 115 20 250 $white $green
$format = [System.Drawing.StringFormat]::new(); $format.Alignment = [System.Drawing.StringAlignment]::Center
$big = [System.Drawing.Font]::new('Segoe UI Semibold', 28); $small = [System.Drawing.Font]::new('Segoe UI', 10.5)
$ink = [System.Drawing.SolidBrush]::new($white); $soft = [System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml('#C8D6D0'))
$c[1].DrawString('Apex SolePOS', $big, $ink, [System.Drawing.RectangleF]::new(0, 260, 480, 60), $format)
$c[1].DrawString('Starting, please wait', $small, $soft, [System.Drawing.RectangleF]::new(0, 372, 480, 30), $format)
$big.Dispose(); $small.Dispose(); $ink.Dispose(); $soft.Dispose(); $format.Dispose(); $c[1].Dispose()
$c[0].Save((Join-Path $folder 'splash.png'), [System.Drawing.Imaging.ImageFormat]::Png); $c[0].Dispose()

# 4. Installer images ---------------------------------------------------------------------------------
foreach ($s in @(@('100', 164, 314, 55, 58), @('150', 246, 471, 83, 87), @('200', 328, 628, 110, 116))) {
    foreach ($image in @(@("wizard-$($s[0]).bmp", $s[1], $s[2]), @("wizard-small-$($s[0]).bmp", $s[3], $s[4]))) {
        $c = New-Canvas $image[1] $image[2] $green
        $side = $image[1] * 0.84
        Draw-Shoe $c[1] (($image[1] - $side) / 2) (($image[2] - $side) / 2) $side $white $green
        $c[1].Dispose()
        $flat = $c[0].Clone([System.Drawing.Rectangle]::new(0, 0, $image[1], $image[2]), [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
        $flat.Save((Join-Path $folder "images\$($image[0])"), [System.Drawing.Imaging.ImageFormat]::Bmp)
        $flat.Dispose(); $c[0].Dispose()
    }
}
Write-Host "Pictures of the general edition written to $folder"
