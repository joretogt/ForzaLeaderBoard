param([string]$OutIco, [string]$PreviewPng)
# Renders the Forza Leaderboard icon (stopwatch on a dark tile) at every Windows
# icon size and packs them into one .ico (PNG-compressed entries).
Add-Type -AssemblyName System.Drawing

function New-IconBitmap([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $u = $s / 256.0
    $boost = if ($s -le 24) { 1.4 } elseif ($s -le 40) { 1.15 } else { 1.0 }  # thicker strokes when tiny
    function P([double]$v) { [single]($v * $u) }

    # Tile: rounded square with a subtle vertical gradient.
    $r = 56; $rect = New-Object System.Drawing.RectangleF (P 4), (P 4), (P 248), (P 248)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = P (2 * $r)
    $path.AddArc($rect.X, $rect.Y, $d, $d, 180, 90)
    $path.AddArc($rect.Right - $d, $rect.Y, $d, $d, 270, 90)
    $path.AddArc($rect.Right - $d, $rect.Bottom - $d, $d, $d, 0, 90)
    $path.AddArc($rect.X, $rect.Bottom - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 0x2A, 0x30, 0x3C)), ([System.Drawing.Color]::FromArgb(255, 0x0E, 0x10, 0x14)), 90.0
    $g.FillPath($bg, $path)

    $accent = [System.Drawing.Color]::FromArgb(255, 0xFF, 0x5A, 0x36)
    $gold = [System.Drawing.Color]::FromArgb(255, 0xF5, 0xC5, 0x42)
    $cx = 128; $cy = 146; $R = 76

    # Crown button + stem on top of the stopwatch.
    $btn = New-Object System.Drawing.SolidBrush $accent
    $g.FillRectangle($btn, (P 104), (P 34), (P 48), (P 22))
    $g.FillRectangle($btn, (P 118), (P 52), (P 20), (P 22))
    # Side button (angled, top right).
    $state = $g.Save()
    $g.TranslateTransform((P 196), (P 76)); $g.RotateTransform(45)
    $g.FillRectangle($btn, (P -14), (P -9), (P 28), (P 18))
    $g.Restore($state)

    # Face + ring.
    $face = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0x16, 0x19, 0x20))
    $g.FillEllipse($face, (P ($cx - $R)), (P ($cy - $R)), (P (2 * $R)), (P (2 * $R)))
    $ring = New-Object System.Drawing.Pen $accent, (P (22 * $boost))
    $g.DrawEllipse($ring, (P ($cx - $R)), (P ($cy - $R)), (P (2 * $R)), (P (2 * $R)))

    # Quarter ticks (skip at tiny sizes where they'd just be noise).
    if ($s -ge 48) {
        $tick = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 0x8A, 0x92, 0xA3)), (P 9)
        $tick.StartCap = 'Round'; $tick.EndCap = 'Round'
        foreach ($a in 0, 90, 180, 270) {
            $rad = $a * [Math]::PI / 180
            $g.DrawLine($tick, (P ($cx + [Math]::Cos($rad) * 50)), (P ($cy + [Math]::Sin($rad) * 50)),
                               (P ($cx + [Math]::Cos($rad) * 60)), (P ($cy + [Math]::Sin($rad) * 60)))
        }
    }

    # Hand pointing to ~2 o'clock in gold, with a hub.
    $hand = New-Object System.Drawing.Pen $gold, (P (16 * $boost))
    $hand.StartCap = 'Round'; $hand.EndCap = 'Round'
    $rad = -50 * [Math]::PI / 180
    $g.DrawLine($hand, (P $cx), (P $cy), (P ($cx + [Math]::Cos($rad) * 50)), (P ($cy + [Math]::Sin($rad) * 50)))
    $hub = New-Object System.Drawing.SolidBrush $gold
    $g.FillEllipse($hub, (P ($cx - 13)), (P ($cy - 13)), (P 26), (P 26))

    $g.Dispose()
    return $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
# 256 px as PNG (standard), smaller sizes as 32-bit DIBs, which every Windows
# component (GDI+, shell, WPF) can read.
function Get-DibBytes([System.Drawing.Bitmap]$b) {
    $s = $b.Width
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter $ms
    $maskStride = [int]([Math]::Ceiling($s / 32.0) * 4)
    $bw.Write([UInt32]40); $bw.Write([Int32]$s); $bw.Write([Int32]($s * 2))   # height covers XOR + AND
    $bw.Write([UInt16]1); $bw.Write([UInt16]32); $bw.Write([UInt32]0)
    $bw.Write([UInt32]($s * $s * 4 + $maskStride * $s)); $bw.Write([Int32]0); $bw.Write([Int32]0)
    $bw.Write([UInt32]0); $bw.Write([UInt32]0)
    for ($y = $s - 1; $y -ge 0; $y--) {          # bottom-up BGRA rows
        for ($x = 0; $x -lt $s; $x++) {
            $c = $b.GetPixel($x, $y)
            $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A)
        }
    }
    $bw.Write((New-Object byte[] ($maskStride * $s)))  # AND mask unused (alpha channel wins)
    $bw.Flush()
    return ,$ms.ToArray()
}

$pngs = foreach ($s in $sizes) {
    $b = New-IconBitmap $s
    if ($s -ge 256) {
        $ms = New-Object System.IO.MemoryStream
        $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $bytes = $ms.ToArray()
        if ($PreviewPng) { $b.Save($PreviewPng, [System.Drawing.Imaging.ImageFormat]::Png) }
    } else {
        $bytes = Get-DibBytes $b
    }
    $b.Dispose()
    ,@($s, $bytes)
}

# ICO container: ICONDIR + ICONDIRENTRY[] + PNG blobs.
$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$pngs.Count)
$offset = 6 + 16 * $pngs.Count
foreach ($p in $pngs) {
    $s = $p[0]; $data = $p[1]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$data.Length); $w.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($p in $pngs) { $w.Write([byte[]]$p[1]) }
$w.Flush()
[System.IO.File]::WriteAllBytes($OutIco, $out.ToArray())
"wrote $OutIco ($($out.Length) bytes, sizes: $($sizes -join ', '))"

