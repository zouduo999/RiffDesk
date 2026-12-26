param([Parameter(Mandatory=$true)][string]$OutputPath)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing
$icons = @()
foreach ($edge in 16, 24, 32, 48, 64, 128, 256) {
    $image = New-Object Drawing.Bitmap $edge,$edge
    $canvas = [Drawing.Graphics]::FromImage($image)
    $paper = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(18,30,41))
    $mint = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(77,225,195))
    $shape = [Drawing.Drawing2D.GraphicsPath]::new()
    $stream = [IO.MemoryStream]::new()
    try {
        $canvas.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $canvas.ScaleTransform($edge/64.0,$edge/64.0)
        $shape.AddArc(1,1,22,22,180,90)
        $shape.AddArc(41,1,22,22,270,90)
        $shape.AddArc(41,41,22,22,0,90)
        $shape.AddArc(1,41,22,22,90,90)
        $shape.CloseFigure()
        $canvas.FillPath($paper,$shape)
        $heights=@(14,32,22,43,18)
        for ($i=0; $i -lt $heights.Length; $i++){
            $h=$heights[$i]
            $canvas.FillRectangle($mint, [float](11+9*$i),[float](32-$h/2),[float]5.5,[float]$h)
        }
        $image.Save($stream,[Drawing.Imaging.ImageFormat]::Png)
        $icons += [pscustomobject]@{ Size=$edge; Data=$stream.ToArray() }
    }finally{
        $stream.Dispose()
        $shape.Dispose()
        $mint.Dispose()
        $paper.Dispose()
        $canvas.Dispose()
        $image.Dispose()
    }
}
$out=[IO.BinaryWriter]::new([IO.File]::Create($OutputPath))
try {
    $out.Write([uint16]0)
    $out.Write([uint16]1)
    $out.Write([uint16]$icons.Length)
    $cursor=6+16*$icons.Length
    foreach($item in $icons){
        $out.Write([byte]($item.Size%256))
        $out.Write([byte]($item.Size%256))
        $out.Write([uint16]0)
        $out.Write([uint16]1)
        $out.Write([uint16]32)
        $out.Write([uint32]$item.Data.Length)
        $out.Write([uint32]$cursor)
        $cursor += $item.Data.Length
    }
    foreach($item in $icons){$out.Write([byte[]]$item.Data)}
}finally{$out.Dispose()}
