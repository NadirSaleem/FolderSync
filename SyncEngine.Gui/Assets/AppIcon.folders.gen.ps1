# Generates the folder-pair AppIcon.ico: one folder in front of another, each filled with a
# four-stop gradient ramp running deep at its lower left to bright at its upper right, and
# each folder's front flap a step further along its own ramp so the fold reads without an
# outline. The technique is Visual Studio's: hue and lightness climb together along one
# diagonal, and every fold is a step along that one ramp rather than a separate colour.
#
# This supersedes nothing: AppIcon.gen.ps1 still draws the two-sheet icon and is left alone,
# so `git checkout -- AppIcon.ico AppIcon-source.png AppIcon-preview.png` puts the old one back.
#
# The installed icon was produced with:
#
#   .\AppIcon.folders.gen.ps1 -OutDir out
#
param(
    [string]$OutDir = 'out',
    [int[]]$Sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256),
    [int]$MasterSize = 1024,

    # how much of the canvas the artwork spans horizontally. Height is governed separately,
    # by $TopRoom and $ShadowRoom below, because the shadow falls outside the shape this
    # measures. A folder pair is wider than it is tall, so width led the fit until
    # $FolderAspect was raised to 1.28; the two axes now land within 0.1% of each other.
    [double]$Fill = 0.97,

    # a folder drawn to Windows' own proportions is 1.33 times wider than tall, which on a
    # square canvas leaves the icon looking small beside app icons that fill their canvas.
    # This stretches each folder vertically about its own centre to buy that height back.
    #
    # Was 1.12, which left the pair spanning 96% of the canvas across but only 88% down --
    # 85% of it by area, so the mark read small in the Start menu, where Windows gives it a
    # fixed 32px box (24px in the All apps list) and the only lever is how much of that box
    # the artwork uses. 1.28 claims the wasted height: 98% down, 95% by area, about 12% more
    # mark in the same box. Width is untouched, being already at the $Fill ceiling, so height
    # was the only axis with anything left in it. The cost is that each folder is now very
    # nearly square (1.04:1 against Windows' 1.33:1) -- visible at 256px, not at 32.
    [double]$FolderAspect = 1.28,

    # the two folders, in the 48-unit grid the design was drawn on: each is the same
    # folder scaled by $FolderScale and moved to its own spot. The gap between them is
    # 4.6 across and 5.4 up, which shows more of the folder behind than a wider, flatter
    # offset would while taking less of the width the fit is competing for.
    [double]$FolderScale = 0.86,
    [double[]]$FrontAt = @(0.36, 3.39),
    [double[]]$BackAt = @(4.96, -2.61),

    # four-stop ramps. Front: FolderSync's own blue to green. Back: orange, built on the same
    # diagonal so hue and lightness still climb together, with the flap ramp sitting about half
    # a stop brighter than the panel's so the fold reads as a step along one ramp.
    #
    # The back folder was Visual Studio's violet (#4B20A0 #8945E1 #C164F2 #FAA9CF panel,
    # #7E3FDA #B35BF0 #DC8CF5 #FFD6EC flap), sampled from devenv.exe's own icon at 256px.
    # Orange keeps the separation that made the violet work — the front folder's palest green
    # lands on the back folder's deepest stop either way, 7.9:1 here against 8.1:1 there — and
    # widens the hue gap, orange being opposite blue rather than beside it. It also stops the
    # icon borrowing a Microsoft product's colour. The trade is that blue against orange is
    # near-complementary and so reads louder than the violet did.
    [string[]]$FrontDeep = @('#0E3C6B', '#1C7FB8', '#35B86B', '#B7F0C0'),
    [string[]]$FrontLight = @('#1E6DA8', '#35A8D6', '#6FD98F', '#DCFBE2'),
    [string[]]$BackDeep = @('#7A2409', '#C2520E', '#F2902E', '#FFD7A3'),
    [string[]]$BackLight = @('#A33A10', '#E2701F', '#FAB05C', '#FFE8C9'),
    [double[]]$Stops = @(0.0, 0.42, 0.72, 1.0),

    # contact shadow under the front folder only, in 1024-space units
    [double]$ShadowDx = 7, [double]$ShadowDy = 11,
    [double]$ShadowSpread = 30, [int]$ShadowAlpha = 38,

    # room the fit leaves above and below the shape, in 48-grid units. The shadow is drawn
    # outside the shape -- $ShadowDy down plus half of $ShadowSpread, so 26 units in 1024
    # space, 1.22 in this grid -- and $Fill knows nothing about it, because it measures the
    # shape alone. While the pair was short that did not matter: the leftover height was
    # margin enough. At $FolderAspect 1.28 it is not, and the shadow gets cut flat by the
    # bottom edge. So the fit now scales to a band inset by these two instead, and centres
    # the shape in that band rather than in the canvas, which lifts it by the difference.
    [double]$ShadowRoom = 1.30,
    [double]$TopRoom = 0.30,

    [double]$CornerRadius = 3.1   # in 48-grid units
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$D = 1024.0
$K = $D / 48.0

# ---------- the design, in the 48-unit grid ----------
# back panel: rounded rect with the tab on the left
$PanelPts = @(
    @(5.6, 10.6), @(17.1, 10.6), @(22.5, 15.4), @(42.4, 15.4), @(42.4, 41.5), @(5.6, 41.5)
)
# front flap: slightly wider than the panel, flaring just below its top edge
$FlapPts = @(
    @(6.4, 20.4), @(41.6, 20.4), @(44.6, 23.6), @(43.4, 37.5),
    @(39.4, 41.2), @(8.6, 41.2), @(4.6, 37.5), @(3.4, 23.6)
)
# where each folder's ramp starts and ends, in the same grid
$RampFrom = @(3.0, 42.0)
$RampTo = @(45.0, 6.0)

# Stretch every y about the folder's own vertical centre. Done once, here, so the shapes,
# the ramp endpoints and the bounding box used by the fit all agree.
$FolderCy = 26.05
function Stretch([double[][]]$pts) {
    $o = @()
    foreach ($p in $pts) { $o += , @($p[0], ($FolderCy + ($p[1] - $FolderCy) * $FolderAspect)) }
    return , $o
}
$PanelPts = Stretch $PanelPts
$FlapPts = Stretch $FlapPts
$RampFrom = @($RampFrom[0], ($FolderCy + ($RampFrom[1] - $FolderCy) * $FolderAspect))
$RampTo = @($RampTo[0], ($FolderCy + ($RampTo[1] - $FolderCy) * $FolderAspect))

# Every point goes through its folder's placement, then one fit transform that centres the
# pair and scales it to $Fill of the canvas, then into 1024 space.
$fs = $FolderScale
$allX = @(); $allY = @()
foreach ($at in @($FrontAt, $BackAt)) {
    foreach ($p in ($PanelPts + $FlapPts)) {
        $allX += $p[0] * $fs + $at[0]
        $allY += $p[1] * $fs + $at[1]
    }
}
$minX = ($allX | Measure-Object -Minimum).Minimum
$maxX = ($allX | Measure-Object -Maximum).Maximum
$minY = ($allY | Measure-Object -Minimum).Minimum
$maxY = ($allY | Measure-Object -Maximum).Maximum
$fitX = (48.0 * $Fill) / ($maxX - $minX)
$fitY = (48.0 - $TopRoom - $ShadowRoom) / ($maxY - $minY)
$fit = [Math]::Min($fitX, $fitY)
$bandCy = ($TopRoom + (48.0 - $ShadowRoom)) / 2.0
$offX = 24.0 - (($minX + $maxX) / 2.0) * $fit
$offY = $bandCy - (($minY + $maxY) / 2.0) * $fit

function Place([double[]]$p, [double[]]$at) {
    $x = ($p[0] * $fs + $at[0]) * $fit + $offX
    $y = ($p[1] * $fs + $at[1]) * $fit + $offY
    return , @(($x * $K), ($y * $K))
}

function New-RoundedPolygon([double[][]]$pts, [double]$r) {
    $n = $pts.Count
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $first = $null; $last = $null
    for ($i = 0; $i -lt $n; $i++) {
        $prev = $pts[($i - 1 + $n) % $n]
        $cur = $pts[$i]
        $next = $pts[($i + 1) % $n]
        $v1x = $prev[0] - $cur[0]; $v1y = $prev[1] - $cur[1]
        $v2x = $next[0] - $cur[0]; $v2y = $next[1] - $cur[1]
        $l1 = [Math]::Sqrt($v1x * $v1x + $v1y * $v1y)
        $l2 = [Math]::Sqrt($v2x * $v2x + $v2y * $v2y)
        $rr = [Math]::Min($r, [Math]::Min($l1 / 2.0, $l2 / 2.0))
        $a = New-Object System.Drawing.PointF (($cur[0] + $v1x / $l1 * $rr), ($cur[1] + $v1y / $l1 * $rr))
        $b = New-Object System.Drawing.PointF (($cur[0] + $v2x / $l2 * $rr), ($cur[1] + $v2y / $l2 * $rr))
        if ($null -eq $first) { $first = $a } else { $path.AddLine($last, $a) }
        $c1 = New-Object System.Drawing.PointF (($a.X + 2.0 / 3.0 * ($cur[0] - $a.X)), ($a.Y + 2.0 / 3.0 * ($cur[1] - $a.Y)))
        $c2 = New-Object System.Drawing.PointF (($b.X + 2.0 / 3.0 * ($cur[0] - $b.X)), ($b.Y + 2.0 / 3.0 * ($cur[1] - $b.Y)))
        $path.AddBezier($a, $c1, $c2, $b)
        $last = $b
    }
    $path.AddLine($last, $first)
    $path.CloseFigure()
    return $path
}

# A four-stop ramp along one folder's diagonal. The vector is pushed past both ends so
# antialiased edge pixels cannot sample outside it and wrap round to the far colour.
function New-RampBrush([string[]]$hexes, [double[]]$at) {
    $p0 = Place $RampFrom $at
    $p1 = Place $RampTo $at
    $dx = ($p1[0] - $p0[0]) * 0.05; $dy = ($p1[1] - $p0[1]) * 0.05
    $a = New-Object System.Drawing.PointF (($p0[0] - $dx), ($p0[1] - $dy))
    $b = New-Object System.Drawing.PointF (($p1[0] + $dx), ($p1[1] + $dy))
    $cols = @()
    foreach ($h in $hexes) { $cols += [System.Drawing.ColorTranslator]::FromHtml($h) }
    $br = New-Object System.Drawing.Drawing2D.LinearGradientBrush $a, $b, $cols[0], $cols[$cols.Count - 1]
    $blend = New-Object System.Drawing.Drawing2D.ColorBlend $cols.Count
    $blend.Colors = $cols
    $blend.Positions = [float[]]$Stops
    $br.InterpolationColors = $blend
    $br.WrapMode = [System.Drawing.Drawing2D.WrapMode]::TileFlipXY
    return $br
}

function New-FolderPaths([double[]]$at) {
    # note the leading comma on each append: without it PowerShell unrolls the x,y pair
    # into two separate elements and the polygon collapses
    $panel = @(); foreach ($p in $PanelPts) { $panel += , (Place $p $at) }
    $flap = @(); foreach ($p in $FlapPts) { $flap += , (Place $p $at) }
    $r = $CornerRadius * $fit * $fs * $K
    return @{
        Panel = (New-RoundedPolygon $panel $r)
        Flap  = (New-RoundedPolygon $flap $r)
    }
}

function Render([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $s = $size / $D
    $g.ScaleTransform($s, $s)

    # A soft shadow without a blur: the offset shape is stroked repeatedly with translucent
    # pens of shrinking width, so the alpha builds towards the shape and falls away from it.
    function CastShadow($path) {
        $sp = $path.Clone()
        $m = New-Object System.Drawing.Drawing2D.Matrix
        $m.Translate([float]$ShadowDx, [float]$ShadowDy)
        $sp.Transform($m)
        $steps = 6
        for ($i = $steps; $i -ge 1; $i--) {
            $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb($ShadowAlpha, 12, 20, 36)), ($ShadowSpread * $i / $steps)
            $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
            $g.DrawPath($pen, $sp)
            $pen.Dispose()
        }
        $core = [int](255 * (1 - [Math]::Pow(1 - $ShadowAlpha / 255.0, $steps)))
        $br = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb($core, 12, 20, 36))
        $g.FillPath($br, $sp)
        $br.Dispose(); $sp.Dispose(); $m.Dispose()
    }

    $back = New-FolderPaths $BackAt
    $front = New-FolderPaths $FrontAt

    $bDeep = New-RampBrush $BackDeep $BackAt
    $bLight = New-RampBrush $BackLight $BackAt
    $fDeep = New-RampBrush $FrontDeep $FrontAt
    $fLight = New-RampBrush $FrontLight $FrontAt

    $g.FillPath($bDeep, $back.Panel)
    $g.FillPath($bLight, $back.Flap)

    # the front folder is lifted off the one behind by its own contact shadow, not by an outline
    CastShadow $front.Panel
    CastShadow $front.Flap
    $g.FillPath($fDeep, $front.Panel)
    $g.FillPath($fLight, $front.Flap)

    foreach ($o in @($bDeep, $bLight, $fDeep, $fLight, $back.Panel, $back.Flap, $front.Panel, $front.Flap)) { $o.Dispose() }
    $g.Dispose()
    return $bmp
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$master = Render $MasterSize
$master.Save((Join-Path $OutDir 'AppIcon-source.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$master.Dispose()

$preview = Render 256
$preview.Save((Join-Path $OutDir 'AppIcon-preview.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$preview.Dispose()

$pngs = @()
foreach ($sz in $Sizes) {
    $bmp = Render $sz
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , @{ Size = $sz; Bytes = $ms.ToArray() }
    $bmp.Save((Join-Path $OutDir "size-$sz.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    $ms.Dispose(); $bmp.Dispose()
}

$icoPath = Join-Path $OutDir 'AppIcon.ico'
$fsOut = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter $fsOut
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$pngs.Count)
$offset = 6 + 16 * $pngs.Count
foreach ($p in $pngs) {
    $dim = if ($p.Size -ge 256) { 0 } else { $p.Size }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$p.Bytes.Length); $bw.Write([uint32]$offset)
    $offset += $p.Bytes.Length
}
foreach ($p in $pngs) { $bw.Write($p.Bytes) }
$bw.Flush(); $bw.Dispose(); $fsOut.Dispose()
Write-Host "wrote $icoPath, AppIcon-source.png, AppIcon-preview.png and per-size PNGs in $OutDir"
