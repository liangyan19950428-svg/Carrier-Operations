param(
    [string]$Source = (Join-Path (Split-Path $PSScriptRoot -Parent) 'release\workshop\cover-master.png'),
    [string]$Destination = (Join-Path (Split-Path $PSScriptRoot -Parent) 'release\workshop\cover.png')
)
$ErrorActionPreference = 'Stop'
# Mechanical export of the approved/generated cover for Steam's preview limit.
# No artwork edits, cropping or new image elements are performed here.
Add-Type -AssemblyName System.Drawing
$original = [Drawing.Image]::FromFile([IO.Path]::GetFullPath($Source))
try {
    if ($original.Width -ne $original.Height) { throw 'Workshop cover must be square.' }
    $target = New-Object Drawing.Bitmap 512,512
    try {
        $canvas = [Drawing.Graphics]::FromImage($target)
        try {
            $canvas.CompositingQuality = [Drawing.Drawing2D.CompositingQuality]::HighQuality
            $canvas.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $canvas.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
            $canvas.DrawImage($original,0,0,512,512)
        } finally { $canvas.Dispose() }
        $target.Save([IO.Path]::GetFullPath($Destination),[Drawing.Imaging.ImageFormat]::Png)
    } finally { $target.Dispose() }
} finally { $original.Dispose() }
$file = Get-Item -LiteralPath $Destination
if ($file.Length -ge 1MB) { throw 'Preview must remain below 1 MB.' }
[pscustomobject]@{path=$file.FullName;bytes=$file.Length;width=512;height=512} | ConvertTo-Json
