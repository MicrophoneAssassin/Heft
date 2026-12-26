# Draws the app icon: a small treemap. Run once; the result is heft.ico.
Add-Type -AssemblyName System.Drawing
$sizes = 16,24,32,48,64,256; $pngs = @()
foreach ($s in $sizes) {
  $b = New-Object Drawing.Bitmap $s,$s; $g = [Drawing.Graphics]::FromImage($b); $u = $s/16.0
  foreach ($r in @(@(1,1,8,14,'#257de0'),@(10,1,5,6,'#f47230'),@(10,8,5,4,'#00b894'),@(10,13,2,2,'#f2a600'),@(13,13,2,2,'#6a4ce2'))) {
    $br = New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml($r[4]))
    $g.FillRectangle($br,[single]($r[0]*$u),[single]($r[1]*$u),[single]($r[2]*$u),[single]($r[3]*$u)) }
  $m = New-Object IO.MemoryStream; $b.Save($m,[Drawing.Imaging.ImageFormat]::Png); $pngs += ,$m.ToArray(); $g.Dispose(); $b.Dispose() }
$o = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $o
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count); $at = 6+16*$sizes.Count
for ($i=0;$i -lt $sizes.Count;$i++) { $d=[byte]($sizes[$i]%256); $w.Write($d);$w.Write($d);$w.Write([uint16]0);$w.Write([uint16]1);$w.Write([uint16]32);$w.Write([uint32]$pngs[$i].Length);$w.Write([uint32]$at);$at+=$pngs[$i].Length }
foreach ($p in $pngs) { $w.Write($p) }
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'heft.ico'), $o.ToArray())
