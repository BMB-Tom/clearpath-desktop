# Regenerates the desktop app's icons, for both editions, from one drawing.
#
# Windows edition, in ClearPath.Desktop\Assets:
#   clearpath.ico           the program icon, and the tray icon when all is well
#   clearpath-failed.ico    tray icon when the N-able agent has failed (red badge)
#   clearpath-unknown.ico   tray icon when the agent's state is unknown (grey)
#
# macOS edition, in ClearPath.Desktop.Mac\Assets:
#   ClearPath.icns              the application's icon (the tile inset and rounded the way macOS apps are)
#   clearpath.png               the icon its windows carry
#   clearpath-tray.png          menu bar icon when all is well
#   clearpath-tray-failed.png   menu bar icon when the agent has failed (red badge)
#   clearpath-tray-unknown.png  menu bar icon when the agent's state is unknown (grey)
#
# The drawing is the BMB Solutions wordmark with CLEARPATH in place of SOLUTIONS: white BMB, a rule, the name, on
# black. The typeface is Montserrat (tools\fonts, SIL Open Font License), the closest match found to the logo; the
# fonts are only needed here, to draw the icons, and are not shipped with the app.
#
# Nine letters cannot be read in a tray-sized icon, so sizes below 40 pixels show BMB and the rule only.
#
# Run with Windows PowerShell or PowerShell 7 on Windows:  .\tools\make-icon.ps1 [-Preview sheet.png]
param(
  [string]$OutDir = (Join-Path $PSScriptRoot '..\ClearPath.Desktop\Assets'),
  [string]$MacOutDir = (Join-Path $PSScriptRoot '..\ClearPath.Desktop.Mac\Assets'),
  # Also write a contact sheet of every size, enlarged, for checking by eye.
  [string]$Preview
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$black = [System.Drawing.Color]::FromArgb(255, 17, 18, 19)
$grey = [System.Drawing.Color]::FromArgb(255, 90, 98, 112)
$soft = [System.Drawing.Color]::FromArgb(255, 214, 214, 214)

# The small sizes, dot by dot: the letters B and M, the space between letters, the space above the rule and the
# rule's thickness, all in pixels.
$b7 = '##.', '#.#', '#.#', '##.', '#.#', '#.#', '##.'
$m7 = '#....#', '##..##', '#.##.#', '#.##.#', '#....#', '#....#', '#....#'
$b9 = '###.', '#..#', '#..#', '#..#', '###.', '#..#', '#..#', '#..#', '###.'
$m9 = '#....#', '##..##', '#.##.#', '#.##.#', '#....#', '#....#', '#....#', '#....#', '#....#'
$b11 = '####.', '#...#', '#...#', '#...#', '#...#', '####.', '#...#', '#...#', '#...#', '#...#', '####.'
$m11 = '#......#', '##....##', '#.#..#.#', '#..##..#', '#..##..#', '#......#', '#......#', '#......#', '#......#', '#......#', '#......#'
$b14 = '######.', '#######', '##...##', '##...##', '##...##', '##...##', '######.', '######.', '##...##', '##...##', '##...##', '##...##', '#######', '######.'
$m14 = @('##........##', '###......###', '####....####', '##.##..##.##', '##..####..##', '##...##...##') + @('##........##') * 8
$smallDesigns = @{
  16 = @{ B = $b7; M = $m7; Gap = 1; RuleGap = 2; Rule = 1 }
  20 = @{ B = $b9; M = $m9; Gap = 2; RuleGap = 2; Rule = 1 }
  24 = @{ B = $b11; M = $m11; Gap = 1; RuleGap = 2; Rule = 1 }
  32 = @{ B = $b14; M = $m14; Gap = 2; RuleGap = 3; Rule = 2 }
  # The menu bar icon of the macOS edition: macOS shows it 18 points high, which is 36 pixels on a Retina screen.
  # The 32-pixel letters are used as they are, with a wider edge around them, so they land on whole pixels there.
  36 = @{ B = $b14; M = $m14; Gap = 2; RuleGap = 3; Rule = 2 }
}

# Each weight is loaded from its own file. The collections are kept so the fonts outlive this function.
$script:collections = @{}
function Get-Font([string]$weight) {
  if (-not $script:collections.ContainsKey($weight)) {
    $collection = New-Object System.Drawing.Text.PrivateFontCollection
    $collection.AddFontFile((Join-Path $PSScriptRoot "fonts\Montserrat-$weight.ttf"))
    $script:collections[$weight] = $collection
  }
  $script:collections[$weight].Families[0]
}

# Draws capitals spread evenly from $left to $right, as the logo does, $capHeight tall with their tops at $top.
function Draw-Justified($g, [string]$text, $family, [single]$capHeight, [single]$left, [single]$right, [single]$top, $brush) {
  $format = [System.Drawing.StringFormat]::GenericTypographic
  $origin = New-Object System.Drawing.PointF(0, 0)
  $reference = New-Object System.Drawing.Drawing2D.GraphicsPath
  $reference.AddString('H', $family, 0, 100.0, $origin, $format)
  $bounds = $reference.GetBounds()
  $scale = $capHeight / $bounds.Height
  $capTop = $bounds.Top
  $glyphs = foreach ($character in $text.ToCharArray()) {
    $glyph = New-Object System.Drawing.Drawing2D.GraphicsPath
    $glyph.AddString([string]$character, $family, 0, 100.0, $origin, $format)
    , $glyph
  }
  $widths = foreach ($glyph in $glyphs) { $glyph.GetBounds().Width * $scale }
  $gap = (($right - $left) - ($widths | Measure-Object -Sum).Sum) / ($glyphs.Count - 1)
  $x = $left
  for ($i = 0; $i -lt $glyphs.Count; $i++) {
    $matrix = New-Object System.Drawing.Drawing2D.Matrix
    $matrix.Translate([single]($x - $glyphs[$i].GetBounds().Left * $scale), [single]($top - $capTop * $scale))
    $matrix.Scale([single]$scale, [single]$scale)
    $glyphs[$i].Transform($matrix)
    $g.FillPath($brush, $glyphs[$i])
    $x += $widths[$i] + $gap
  }
}

# $corner is the corner's diameter as a share of the tile: slight on Windows, rounder for a macOS app icon.
function New-IconBitmap([int]$size, [string]$state, [double]$corner = 0.16) {
  $bitmap = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [System.Drawing.Graphics]::FromImage($bitmap)
  $g.SmoothingMode = 'AntiAlias'
  $g.PixelOffsetMode = 'HighQuality'

  # The tile: the logo's black, or grey when the agent's state is unknown. Slightly rounded corners.
  $tile = New-Object System.Drawing.SolidBrush($(if ($state -eq 'unknown') { $grey } else { $black }))
  $diameter = [Math]::Max(2, [Math]::Round($size * $corner))
  $path = New-Object System.Drawing.Drawing2D.GraphicsPath
  $path.AddArc(0, 0, $diameter, $diameter, 180, 90)
  $path.AddArc($size - $diameter, 0, $diameter, $diameter, 270, 90)
  $path.AddArc($size - $diameter, $size - $diameter, $diameter, $diameter, 0, 90)
  $path.AddArc(0, $size - $diameter, $diameter, $diameter, 90, 90)
  $path.CloseFigure()
  $g.FillPath($tile, $path)

  $white = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
  $softBrush = New-Object System.Drawing.SolidBrush($soft)

  if ($size -lt 40) {
    # Small: BMB and the rule, drawn dot by dot. A typeface scaled this small turns to a smear; letters placed on
    # the pixel grid stay sharp.
    $design = $smallDesigns[$size]
    $letters = $design.B, $design.M, $design.B
    $height = $design.B.Count
    $width = ($letters | ForEach-Object { $_[0].Length } | Measure-Object -Sum).Sum + 2 * $design.Gap
    $left = [Math]::Floor(($size - $width) / 2)
    $top = [Math]::Floor(($size - ($height + $design.RuleGap + $design.Rule)) / 2)
    $g.SmoothingMode = 'None'
    $g.PixelOffsetMode = 'None'
    $x = $left
    foreach ($letter in $letters) {
      for ($row = 0; $row -lt $height; $row++) {
        for ($column = 0; $column -lt $letter[$row].Length; $column++) {
          if ($letter[$row][$column] -eq '#') { $g.FillRectangle($white, [int]($x + $column), [int]($top + $row), 1, 1) }
        }
      }
      $x += $letter[0].Length + $design.Gap
    }
    $g.FillRectangle($softBrush, [int]$left, [int]($top + $height + $design.RuleGap), [int]$width, [int]$design.Rule)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
  }
  else {
    # Large: the whole wordmark, in the logo's proportions.
    $pad = $size * 0.11
    $width = $size - 2 * $pad
    $cap = $width * 0.30
    $nameCap = $width * 0.108
    $rule = [Math]::Max(1, [Math]::Round($size / 110))
    $gapAbove = $cap * 0.46
    $gapBelow = $cap * 0.36
    $top = ($size - ($cap + $gapAbove + $rule + $gapBelow + $nameCap)) / 2
    Draw-Justified $g 'BMB' (Get-Font $(if ($size -ge 128) { 'Light' } else { 'Medium' })) $cap $pad ($size - $pad) $top $white
    $ruleTop = [Math]::Round($top + $cap + $gapAbove)
    $g.SmoothingMode = 'None'
    $g.FillRectangle($softBrush, [int][Math]::Round($pad), [int]$ruleTop, [int][Math]::Round($width), [int]$rule)
    $g.SmoothingMode = 'AntiAlias'
    Draw-Justified $g 'CLEARPATH' (Get-Font $(if ($size -ge 128) { 'Medium' } else { 'SemiBold' })) $nameCap $pad ($size - $pad) ($ruleTop + $rule + $gapBelow) $softBrush
  }

  if ($state -eq 'failed') {
    # A white-ringed red badge with an exclamation mark in the lower-right corner, readable without colour.
    $unit = $size / 32.0
    $badge = 15 * $unit
    $corner = $size - $badge
    $g.FillEllipse($white, [single]($corner - $unit), [single]($corner - $unit), [single]($badge + $unit), [single]($badge + $unit))
    $red = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 214, 40, 40))
    $g.FillEllipse($red, [single]$corner, [single]$corner, [single]($badge - $unit), [single]($badge - $unit))
    $centre = $corner + ($badge - $unit) / 2
    $mark = New-Object System.Drawing.Pen([System.Drawing.Color]::White, [single](2.2 * $unit))
    $mark.StartCap = 'Round'; $mark.EndCap = 'Round'
    $g.DrawLine($mark, [single]$centre, [single]($centre - 3.6 * $unit), [single]$centre, [single]($centre + 0.6 * $unit))
    $g.FillEllipse($white, [single]($centre - 1.2 * $unit), [single]($centre + 2.6 * $unit), [single](2.4 * $unit), [single](2.4 * $unit))
  }
  $g.Dispose()
  $bitmap
}

# ICO container: a 6-byte header, one 16-byte directory entry per image, then each image as PNG.
function Save-Icon([string]$file, [string]$state) {
  $images = foreach ($size in $sizes) {
    $bitmap = New-IconBitmap $size $state
    $stream = New-Object System.IO.MemoryStream
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    , @($size, $stream.ToArray())
  }
  $out = New-Object System.IO.MemoryStream
  $writer = New-Object System.IO.BinaryWriter($out)
  $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$images.Count)
  $offset = 6 + 16 * $images.Count
  foreach ($image in $images) {
    $size = $image[0]; $bytes = $image[1]
    $writer.Write([byte]($size % 256)); $writer.Write([byte]($size % 256))   # 256 is stored as 0
    $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]$bytes.Length); $writer.Write([uint32]$offset)
    $offset += $bytes.Length
  }
  foreach ($image in $images) { $writer.Write([byte[]]$image[1]) }
  [System.IO.File]::WriteAllBytes($file, $out.ToArray())
  "Wrote $file ($($out.Length) bytes)"
}

function Get-PngBytes($bitmap) {
  $stream = New-Object System.IO.MemoryStream
  $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
  $bitmap.Dispose()
  , $stream.ToArray()
}

function Save-Png([string]$file, $bitmap) {
  [System.IO.File]::WriteAllBytes($file, (Get-PngBytes $bitmap))
  "Wrote $file"
}

# A macOS application icon leaves clear space around its tile and rounds the corners more than Windows does. Below
# 64 pixels there is no room for that, and the plain tile is used.
function New-MacAppBitmap([int]$size) {
  if ($size -lt 64) { return New-IconBitmap $size 'ok' }
  $inner = [int][Math]::Round($size * 0.82)
  $tile = New-IconBitmap $inner 'ok' 0.45
  $bitmap = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [System.Drawing.Graphics]::FromImage($bitmap)
  $offset = [int][Math]::Floor(($size - $inner) / 2)
  $g.DrawImageUnscaled($tile, $offset, $offset)
  $g.Dispose()
  $tile.Dispose()
  $bitmap
}

# ICNS container: 'icns' and the file's length, then each picture as a four-letter type, its length and a PNG. Numbers
# are stored high byte first. The types are the ones macOS reads as PNG: 16, 32, 128 and 256 points, each at 1x and 2x,
# and 512 at both.
function Save-Icns([string]$file) {
  $types = [ordered]@{ ic11 = 32; ic12 = 64; ic07 = 128; ic13 = 256; ic08 = 256; ic14 = 512; ic09 = 512; ic10 = 1024 }
  function Get-BigEndian([int]$number) {
    $bytes = [System.BitConverter]::GetBytes([uint32]$number)
    if ([System.BitConverter]::IsLittleEndian) { [Array]::Reverse($bytes) }
    , $bytes
  }
  $body = New-Object System.IO.MemoryStream
  $made = @{}
  foreach ($type in $types.Keys) {
    $size = $types[$type]
    if (-not $made.ContainsKey($size)) { $made[$size] = Get-PngBytes (New-MacAppBitmap $size) }
    $png = [byte[]]$made[$size]
    $body.Write([System.Text.Encoding]::ASCII.GetBytes($type), 0, 4)
    $body.Write((Get-BigEndian ($png.Length + 8)), 0, 4)
    $body.Write($png, 0, $png.Length)
  }
  $out = New-Object System.IO.MemoryStream
  $out.Write([System.Text.Encoding]::ASCII.GetBytes('icns'), 0, 4)
  $out.Write((Get-BigEndian ($body.Length + 8)), 0, 4)
  $body.WriteTo($out)
  [System.IO.File]::WriteAllBytes($file, $out.ToArray())
  "Wrote $file ($($out.Length) bytes)"
}

New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
Save-Icon (Join-Path $OutDir 'clearpath.ico') 'ok'
Save-Icon (Join-Path $OutDir 'clearpath-failed.ico') 'failed'
Save-Icon (Join-Path $OutDir 'clearpath-unknown.ico') 'unknown'
"Sizes: $($sizes -join ', ')"

New-Item -ItemType Directory -Force $MacOutDir | Out-Null
$MacOutDir = (Resolve-Path $MacOutDir).Path
Save-Icns (Join-Path $MacOutDir 'ClearPath.icns')
Save-Png (Join-Path $MacOutDir 'clearpath.png') (New-IconBitmap 256 'ok')
Save-Png (Join-Path $MacOutDir 'clearpath-tray.png') (New-IconBitmap 36 'ok')
Save-Png (Join-Path $MacOutDir 'clearpath-tray-failed.png') (New-IconBitmap 36 'failed')
Save-Png (Join-Path $MacOutDir 'clearpath-tray-unknown.png') (New-IconBitmap 36 'unknown')

if ($Preview) {
  # Every size at its real size and enlarged without smoothing, on a dark and a light taskbar colour.
  $zoom = 6
  $shown = $sizes | Where-Object { $_ -le 64 }
  $rowHeight = 64 * $zoom + 40
  $sheetWidth = (($shown | ForEach-Object { $_ * $zoom + 24 }) | Measure-Object -Sum).Sum + 24
  $sheet = New-Object System.Drawing.Bitmap([int]$sheetWidth, [int]($rowHeight * 3 + 300))
  $g = [System.Drawing.Graphics]::FromImage($sheet)
  $g.InterpolationMode = 'NearestNeighbor'; $g.PixelOffsetMode = 'Half'
  $label = New-Object System.Drawing.Font('Segoe UI', 10)
  $row = 0
  foreach ($case in @(@('ok', 32, 32, 32, 'White'), @('ok', 243, 243, 243, 'Black'), @('failed', 32, 32, 32, 'White'))) {
    $g.FillRectangle((New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb($case[1], $case[2], $case[3]))), 0, $row * $rowHeight, $sheet.Width, $rowHeight)
    $x = 12
    foreach ($size in $shown) {
      $bitmap = New-IconBitmap $size $case[0]
      $g.DrawImage($bitmap, $x, $row * $rowHeight + 8, $size * $zoom, $size * $zoom)
      $g.DrawImage($bitmap, $x, $row * $rowHeight + 8 + $size * $zoom + 4, $size, $size)
      $g.DrawString("$size", $label, (New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromName($case[4]))), $x + $size + 6, $row * $rowHeight + 8 + $size * $zoom + 4)
      $x += $size * $zoom + 24
    }
    $row++
  }
  $g.FillRectangle((New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(243, 243, 243))), 0, $row * $rowHeight, $sheet.Width, 300)
  $g.InterpolationMode = 'HighQualityBicubic'
  $g.DrawImage((New-IconBitmap 256 'ok'), 12, $row * $rowHeight + 22, 256, 256)
  $g.DrawImage((New-IconBitmap 256 'unknown'), 290, $row * $rowHeight + 22, 256, 256)
  $g.DrawImage((New-IconBitmap 256 'failed'), 568, $row * $rowHeight + 22, 256, 256)
  $g.Dispose()
  $sheet.Save($Preview, [System.Drawing.Imaging.ImageFormat]::Png)
  "Wrote preview $Preview"
}
