Add-Type -AssemblyName System.Drawing
$dir = New-Item -ItemType Directory -Force "$PSScriptRoot/../Aster/Assets"
$ico = [IO.BinaryWriter]::new([IO.File]::Create("$dir/app.ico"))
$sizes = @(16,24,32,48,64,128,256)
$ico.Write([uint16]0)
$ico.Write([uint16]1)
$ico.Write([uint16]$sizes.Count)
$offset = 6+16*$sizes.Count
$images = [Collections.Generic.List[byte[]]]::new()
foreach ($size in $sizes) {
    $bmp = [Drawing.Bitmap]::new($size,$size)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.ScaleTransform($size/64,$size/64)
    $path = [Drawing.Drawing2D.GraphicsPath]::new()
    $path.AddArc(2,7,12,12,180,90)
    $path.AddArc(50,7,12,12,270,90)
    $path.AddArc(50,45,12,12,0,90)
    $path.AddArc(2,45,12,12,90,90)
    $path.CloseFigure()
    $g.FillPath([Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(26,33,46)),$path)
    $g.DrawPath([Drawing.Pen]::new([Drawing.Color]::SlateGray,2),$path)
    $pen = [Drawing.Pen]::new([Drawing.Color]::White,5)
    $pen.LineJoin = 'Round'
    $g.DrawLines($pen,[Drawing.Point[]]@([Drawing.Point]::new(14,20),[Drawing.Point]::new(27,32),[Drawing.Point]::new(14,44)))
    $g.DrawLine([Drawing.Pen]::new([Drawing.Color]::DeepSkyBlue,5),32,43,50,43)
    $buffer = [IO.MemoryStream]::new()
    $bmp.Save($buffer,[Drawing.Imaging.ImageFormat]::Png)
    $images.Add($buffer.ToArray())
    $ico.Write([byte]($size%256))
    $ico.Write([byte]($size%256))
    $ico.Write([uint16]0)
    $ico.Write([uint16]1)
    $ico.Write([uint16]32)
    $ico.Write([int]$buffer.Length)
    $ico.Write([int]$offset)
    $offset += $buffer.Length
    $g.Dispose()
    $bmp.Dispose()
}
foreach($bytes in $images){$ico.Write($bytes)}
$ico.Dispose()
