Add-Type -AssemblyName System.Drawing

$sizes = 16,32,48,64,128,256
$frames = @()
$bg = [System.Drawing.Color]::FromArgb(255,37,99,235)
$paper = [System.Drawing.Color]::FromArgb(255,248,250,252)

foreach ($sz in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap($sz, $sz)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)
    $sd = [float]$sz

    # 圆角底
    $r = [float]([math]::Max(2, [int]($sz * 0.2)))
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $path.AddArc(0, 0, $d, $d, 180, 90)
    $path.AddArc($sd-$d-1, 0, $d, $d, 270, 90)
    $path.AddArc($sd-$d-1, $sd-$d-1, $d, $d, 0, 90)
    $path.AddArc(0, $sd-$d-1, $d, $d, 90, 90)
    $path.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush($bg)), $path)

    # 信封
    $x1 = $sd * 0.2; $x2 = $sd * 0.8
    $y1 = $sd * 0.3; $y2 = $sd * 0.7
    $brush = New-Object System.Drawing.SolidBrush($paper)
    $env = New-Object System.Drawing.RectangleF([float]$x1, [float]$y1, [float]($x2-$x1), [float]($y2-$y1))
    $g.FillRectangle($brush, $env)

    $pen = New-Object System.Drawing.Pen($bg, [float]([math]::Max(1.0, $sd * 0.06)))
    $cx = $sd * 0.5
    $cy = $sd * 0.47
    $g.DrawLine($pen, [float]$x1, [float]$y1, [float]$cx, [float]$cy)
    $g.DrawLine($pen, [float]$x2, [float]$y1, [float]$cx, [float]$cy)

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $frames += ,@($sz, $ms.ToArray())
    $pen.Dispose(); $brush.Dispose(); $g.Dispose(); $bmp.Dispose(); $ms.Dispose()
}

$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter($out)
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($f in $frames) {
    $size = $f[0]; $data = $f[1]
    $bw.Write([Byte]($(if ($size -ge 256) { 0 } else { $size })))
    $bw.Write([Byte]($(if ($size -ge 256) { 0 } else { $size })))
    $bw.Write([Byte]0); $bw.Write([Byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$data.Length); $bw.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($f in $frames) { $bw.Write($f[1]) }
$bw.Flush()
[System.IO.File]::WriteAllBytes('E:\Projects\邮件查看\app.ico', $out.ToArray())
$bw.Dispose(); $out.Dispose()
Write-Output ("icon: " + (Get-Item 'E:\Projects\邮件查看\app.ico').Length + " bytes")
