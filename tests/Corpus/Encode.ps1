# Prepare a separate set of credited photographs with the Windows PNG encoder.
param([Parameter(Mandatory)][string]$Source, [Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
foreach ($path in Get-ChildItem -LiteralPath $Source -File) {
    $image = [Drawing.Bitmap]::new($path.FullName)
    try {
        $image.Save((Join-Path $Destination ($path.BaseName + '.png')), [Drawing.Imaging.ImageFormat]::Png)
    } finally { $image.Dispose() }
}
