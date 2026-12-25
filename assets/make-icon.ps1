# Draws assets\app.ico: magenta crop marks around a white frame.
Add-Type -AssemblyName System.Drawing
$sizes = 16,20,24,32,48,64,256
$images = foreach ($n in $sizes) {
  $b = New-Object Drawing.Bitmap $n,$n
  $g = [Drawing.Graphics]::FromImage($b); $g.SmoothingMode = 'AntiAlias'
  $u = $n / 32.0; $p = New-Object Drawing.Drawing2D.GraphicsPath; $d = 14*$u; $m = $n - $d - 0.5
  $p.AddArc(0,0,$d,$d,180,90); $p.AddArc($m,0,$d,$d,270,90); $p.AddArc($m,$m,$d,$d,0,90); $p.AddArc(0,$m,$d,$d,90,90); $p.CloseFigure()
  $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(208,0,106))), $p)
  $w = New-Object Drawing.Pen ([Drawing.Color]::White), ([Math]::Max(1.6, 2.6*$u))
  foreach ($l in @(11,5,11,21),@(5,11,8,11),@(11,21,21,21),@(21,24,21,27),@(21,21,21,11),@(24,21,27,21),@(21,11,14,11)) { $g.DrawLine($w, $l[0]*$u,$l[1]*$u,$l[2]*$u,$l[3]*$u) }
  $s = New-Object IO.MemoryStream
  if ($n -eq 256) { $b.Save($s, [Drawing.Imaging.ImageFormat]::Png) }
  else {
    $o = New-Object IO.BinaryWriter $s
    $o.Write([int]40); $o.Write([int]$n); $o.Write([int]($n*2)); $o.Write([int16]1); $o.Write([int16]32); 1..6 | % { $o.Write([int]0) }
    for ($y=$n-1; $y -ge 0; $y--) { for ($x=0; $x -lt $n; $x++) { $o.Write($b.GetPixel($x,$y).ToArgb()) } }
    $o.Write((New-Object byte[] ([int]([Math]::Ceiling($n/32)*4*$n)))); $o.Flush()
  }
  ,$s.ToArray()
}
$f = New-Object IO.BinaryWriter ([IO.File]::Create("$PSScriptRoot\app.ico"))
$f.Write([int16]0); $f.Write([int16]1); $f.Write([int16]$sizes.Count); $off = 6 + 16*$sizes.Count
for ($i=0; $i -lt $sizes.Count; $i++) {
  $n = $sizes[$i] % 256; $f.Write([byte]$n); $f.Write([byte]$n); $f.Write([int16]0); $f.Write([int16]1); $f.Write([int16]32)
  $f.Write([int]$images[$i].Length); $f.Write([int]$off); $off += $images[$i].Length
}
$images | % { $f.Write([byte[]]$_) }; $f.Close()
