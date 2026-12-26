<#
.SYNOPSIS
  Generates the application's derived brand images from the official logo.
.DESCRIPTION
  Outputs (all re-creatable, committed so a build machine needs no extra tools):
    Assets/Icons/app.ico                Application icon: the logo's symbol without its wide margin, on a rounded
                                        tile in the logo's own background colour.
    Assets/Icons/app-256.png            The same icon at 256 px, for review and documentation.
    Assets/Branding/splash.png          Start-up splash: the complete original logo, scaled only, with the shop's name
                                        (from Brands/d-house-of-super-steps/brand.json) under it.
    installer/images/wizard-*.bmp       Inno Setup wizard side image: the complete original logo, scaled only.
    installer/images/wizard-small-*.bmp Inno Setup wizard header image: the symbol.

  Rules (AGENTS.md rule 12): the logo is only scaled uniformly with high-quality filtering. The symbol is a
  rectangular crop of the original pixels; nothing is redrawn, recoloured or stretched.
#>
param(
    [string]$Logo = (Join-Path $PSScriptRoot '..\Assets\Branding\d-house-of-super-steps-logo.jpg')
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$source = [System.Drawing.Bitmap]::FromFile((Resolve-Path $Logo))

# The whole symbol without the empty margin, in pixels of the 1280 x 1280 logo (the symbol covers 261..1019 x 134..1146).
# Choose it again when the logo file changes.
if ($source.Width -ne 1280 -or $source.Height -ne 1280) { throw 'The logo has another size: set $symbolRect for it first.' }
$symbolRect = [System.Drawing.Rectangle]::new(110, 110, 1060, 1060)
# The logo's own background colour (sampled), used to pad the icon tile and the splash image.
$logoBackground = $source.GetPixel(2, 2)
$border = [System.Drawing.ColorTranslator]::FromHtml('#3A3A3A')
$muted = [System.Drawing.ColorTranslator]::FromHtml('#C8C8C8')

function New-Canvas([int]$w, [int]$h, [System.Drawing.Imaging.PixelFormat]$format = [System.Drawing.Imaging.PixelFormat]::Format32bppArgb) {
    $bmp = [System.Drawing.Bitmap]::new($w, $h, $format)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
    return @($bmp, $g)
}

# Draws $srcRect of $image centred inside $box, scaled uniformly to fit (never stretched or cropped further).
function Draw-Fit($g, $image, [System.Drawing.Rectangle]$srcRect, [System.Drawing.RectangleF]$box) {
    $scale = [Math]::Min($box.Width / $srcRect.Width, $box.Height / $srcRect.Height)
    $w = $srcRect.Width * $scale; $h = $srcRect.Height * $scale
    $dest = [System.Drawing.RectangleF]::new($box.X + ($box.Width - $w) / 2, $box.Y + ($box.Height - $h) / 2, $w, $h)
    $attributes = [System.Drawing.Imaging.ImageAttributes]::new()
    $attributes.SetWrapMode([System.Drawing.Drawing2D.WrapMode]::TileFlipXY)   # no dark fringe at the edges
    $g.DrawImage($image, [System.Drawing.Rectangle]::new([int][Math]::Round($dest.X), [int][Math]::Round($dest.Y), [int][Math]::Round($w), [int][Math]::Round($h)),
        $srcRect.X, $srcRect.Y, $srcRect.Width, $srcRect.Height, [System.Drawing.GraphicsUnit]::Pixel, $attributes)
    $attributes.Dispose()
}

function New-RoundedPath([System.Drawing.RectangleF]$r, [float]$radius) {
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $d = $radius * 2
    $path.AddArc($r.X, $r.Y, $d, $d, 180, 90)
    $path.AddArc($r.Right - $d, $r.Y, $d, $d, 270, 90)
    $path.AddArc($r.Right - $d, $r.Bottom - $d, $d, $d, 0, 90)
    $path.AddArc($r.X, $r.Bottom - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

$fullRect = [System.Drawing.Rectangle]::new(0, 0, $source.Width, $source.Height)

# 2. Application icon ------------------------------------------------------------------------------------
function New-IconFrame([int]$size) {
    $c = New-Canvas $size $size
    $g = $c[1]
    $g.Clear([System.Drawing.Color]::Transparent)
    $inset = [Math]::Max(0.5, $size * 0.02)
    $tile = [System.Drawing.RectangleF]::new($inset, $inset, $size - 2 * $inset, $size - 2 * $inset)
    $path = New-RoundedPath $tile ($size * 0.2)
    $brush = [System.Drawing.SolidBrush]::new($logoBackground)
    $g.FillPath($brush, $path)
    $brush.Dispose(); $path.Dispose()
    $pad = $size * 0.09   # keeps the square inside the rounded corners
    Draw-Fit $g $source $symbolRect ([System.Drawing.RectangleF]::new($pad, $pad, $size - 2 * $pad, $size - 2 * $pad))
    $g.Dispose()
    $stream = [System.IO.MemoryStream]::new()
    $c[0].Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $c[0].Dispose()
    return ,$stream.ToArray()
}

$sizes = 256, 64, 48, 40, 32, 24, 20, 16
$frames = foreach ($size in $sizes) { [pscustomobject]@{ Size = $size; Bytes = (New-IconFrame $size) } }
$out = [System.IO.MemoryStream]::new()
$writer = [System.IO.BinaryWriter]::new($out)
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($f in $frames) {
    $dim = if ($f.Size -ge 256) { 0 } else { $f.Size }
    $writer.Write([byte]$dim); $writer.Write([byte]$dim); $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]([byte[]]$f.Bytes).Length); $writer.Write([uint32]$offset)
    $offset += ([byte[]]$f.Bytes).Length
}
foreach ($f in $frames) { $writer.Write([byte[]]$f.Bytes) }
$writer.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $root 'Assets\Icons\app.ico'), $out.ToArray())
[System.IO.File]::WriteAllBytes((Join-Path $root 'Assets\Icons\app-256.png'), $frames[0].Bytes)

# 3. Splash screen ---------------------------------------------------------------------------------------
$c = New-Canvas 480 440
$g = $c[1]
$g.Clear($logoBackground)
$pen = [System.Drawing.Pen]::new($border, 1)
$g.DrawRectangle($pen, 0, 0, 479, 439)
$pen.Dispose()
Draw-Fit $g $source $fullRect ([System.Drawing.RectangleF]::new(90, 20, 300, 300))
$shopName = (Get-Content (Join-Path $root 'Brands\d-house-of-super-steps\brand.json') -Raw -Encoding UTF8 | ConvertFrom-Json).businessName
$nameFont = [System.Drawing.Font]::new('Segoe UI Semibold', 20, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Point)
$nameFormat = [System.Drawing.StringFormat]::new()
$nameFormat.Alignment = [System.Drawing.StringAlignment]::Center
$g.DrawString($shopName, $nameFont, [System.Drawing.Brushes]::White, [System.Drawing.RectangleF]::new(0, 324, 480, 44), $nameFormat)
$nameFont.Dispose(); $nameFormat.Dispose()
$font = [System.Drawing.Font]::new('Segoe UI', 10.5, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Point)
$textBrush = [System.Drawing.SolidBrush]::new($muted)
$format = [System.Drawing.StringFormat]::new()
$format.Alignment = [System.Drawing.StringAlignment]::Center
$g.DrawString('Starting, please wait   |   Powered by Apex SolePOS', $font, $textBrush, [System.Drawing.RectangleF]::new(0, 386, 480, 30), $format)
$font.Dispose(); $textBrush.Dispose(); $format.Dispose(); $g.Dispose()
$c[0].Save((Join-Path $root 'Assets\Branding\splash.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$c[0].Dispose()

# 4. Installer wizard images (24-bit BMP, one per DPI scale) --------------------------------------------
New-Item -ItemType Directory -Force (Join-Path $root 'installer\images') | Out-Null
$rgb = [System.Drawing.Imaging.PixelFormat]::Format24bppRgb
foreach ($scale in @(@{ Name = '100'; W = 164; H = 314; SW = 55; SH = 58 },
                     @{ Name = '150'; W = 246; H = 471; SW = 83; SH = 87 },
                     @{ Name = '200'; W = 328; H = 628; SW = 110; SH = 116 })) {
    $c = New-Canvas $scale.W $scale.H $rgb
    $c[1].Clear($logoBackground)
    $margin = $scale.W * 0.08
    Draw-Fit $c[1] $source $fullRect ([System.Drawing.RectangleF]::new($margin, $margin, $scale.W - 2 * $margin, $scale.H - 2 * $margin))
    $c[1].Dispose()
    $c[0].Save((Join-Path $root "installer\images\wizard-$($scale.Name).bmp"), [System.Drawing.Imaging.ImageFormat]::Bmp)
    $c[0].Dispose()

    $c = New-Canvas $scale.SW $scale.SH $rgb
    $c[1].Clear($logoBackground)
    $pad = $scale.SW * 0.06
    Draw-Fit $c[1] $source $symbolRect ([System.Drawing.RectangleF]::new($pad, $pad, $scale.SW - 2 * $pad, $scale.SH - 2 * $pad))
    $c[1].Dispose()
    $c[0].Save((Join-Path $root "installer\images\wizard-small-$($scale.Name).bmp"), [System.Drawing.Imaging.ImageFormat]::Bmp)
    $c[0].Dispose()
}

$source.Dispose()
Write-Host 'Brand assets written: Assets/Branding/splash.png, Assets/Icons/app.ico, installer/images/*.bmp'
