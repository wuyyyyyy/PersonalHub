param(
    [string]$OutIco = (Join-Path $PSScriptRoot "app.ico"),
    [string]$PreviewPng = ""
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

function New-RingBitmap {
    param(
        [int]$Size,
        [System.Drawing.Color]$OuterColor,
        [System.Drawing.Color]$InnerColor,
        [bool]$TransparentCenter = $false,
        [bool]$IsAlert = $false
    )
    $bmp = New-Object System.Drawing.Bitmap($Size, $Size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
        $g.Clear([System.Drawing.Color]::Transparent)

        $pad = [float]($Size * 0.0625)
        $outerD = [float]($Size - 2.0 * $pad)
        $outerBrush = New-Object System.Drawing.SolidBrush($OuterColor)
        try {
            $g.FillEllipse($outerBrush, $pad, $pad, $outerD, $outerD)
        } finally {
            $outerBrush.Dispose()
        }

        if ($IsAlert) {
            $innerD = [float]($Size * 0.44)
        } else {
            $innerD = [float]($Size * 0.34)
        }

        $innerXY = [float](($Size - $innerD) / 2.0)
        if ($TransparentCenter) {
            $g.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
            $clearBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::Transparent)
            try {
                $g.FillEllipse($clearBrush, $innerXY, $innerXY, $innerD, $innerD)
            } finally {
                $clearBrush.Dispose()
                $g.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceOver
            }
        } else {
            $innerBrush = New-Object System.Drawing.SolidBrush($InnerColor)
            try {
                $g.FillEllipse($innerBrush, $innerXY, $innerXY, $innerD, $innerD)
            } finally {
                $innerBrush.Dispose()
            }
        }
    } finally {
        $g.Dispose()
    }
    return $bmp
}

function Write-MultiSizeIco {
    param(
        [string]$Path,
        [int[]]$Sizes,
        [System.Drawing.Color]$OuterColor,
        [System.Drawing.Color]$InnerColor
    )
    $pngChunks = New-Object System.Collections.Generic.List[byte[]]
    foreach ($sz in $Sizes) {
        $bmp = New-RingBitmap -Size $sz -OuterColor $OuterColor -InnerColor $InnerColor
        try {
            $ms = New-Object System.IO.MemoryStream
            try {
                $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
                $pngChunks.Add($ms.ToArray())
            } finally {
                $ms.Dispose()
            }
        } finally {
            $bmp.Dispose()
        }
    }

    $dir = Split-Path -Parent $Path
    if ($dir -and -not (Test-Path $dir)) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }

    $fs = [System.IO.File]::Create($Path)
    $bw = New-Object System.IO.BinaryWriter($fs)
    try {
        $bw.Write([uint16]0)
        $bw.Write([uint16]1)
        $bw.Write([uint16]$Sizes.Count)

        $offset = 6 + (16 * $Sizes.Count)
        for ($i = 0; $i -lt $Sizes.Count; $i++) {
            $sz = $Sizes[$i]
            $dim = if ($sz -ge 256) { [byte]0 } else { [byte]$sz }
            $data = $pngChunks[$i]
            $bw.Write($dim)
            $bw.Write($dim)
            $bw.Write([byte]0)
            $bw.Write([byte]0)
            $bw.Write([uint16]1)
            $bw.Write([uint16]32)
            $bw.Write([uint32]$data.Length)
            $bw.Write([uint32]$offset)
            $offset += $data.Length
        }
        foreach ($data in $pngChunks) {
            $bw.Write($data)
        }
    } finally {
        $bw.Dispose()
        $fs.Dispose()
    }
}

$green = [System.Drawing.Color]::FromArgb(34, 197, 94)
$gray  = [System.Drawing.Color]::FromArgb(110, 125, 145)
$red   = [System.Drawing.Color]::FromArgb(239, 68, 68)
$blue  = [System.Drawing.Color]::FromArgb(59, 130, 246)
$white = [System.Drawing.Color]::White

Write-MultiSizeIco -Path $OutIco -Sizes @(16, 24, 32, 48, 64, 128, 256) -OuterColor $green -InnerColor $white
Write-Host ("Generated ICO: " + $OutIco)

if ($PreviewPng) {
    $canvas = New-Object System.Drawing.Bitmap(820, 220)
    $cg = [System.Drawing.Graphics]::FromImage($canvas)
    try {
        $cg.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $cg.Clear([System.Drawing.Color]::FromArgb(245, 245, 245))
        $darkBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(28, 28, 28))
        $cg.FillRectangle($darkBrush, 0, 110, 820, 110)
        $darkBrush.Dispose()

        $items = @(
            @{ Label = "User";        Outer = $gray;  Inner = $white; IsAlert = $false },
            @{ Label = "Admin";       Outer = $green; Inner = $white; IsAlert = $false },
            @{ Label = "Done+User";   Outer = $gray;  Inner = $blue;  IsAlert = $true  },
            @{ Label = "Done+Admin";  Outer = $green; Inner = $blue;  IsAlert = $true  },
            @{ Label = "Alert+User";  Outer = $gray;  Inner = $red;   IsAlert = $true  },
            @{ Label = "Alert+Admin"; Outer = $green; Inner = $red;   IsAlert = $true  }
        )
        $font = New-Object System.Drawing.Font("Segoe UI", 9)
        $textLight = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::Black)
        $textDark  = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
        for ($i = 0; $i -lt $items.Count; $i++) {
            $x = 30 + $i * 130
            $it = $items[$i]
            $b48 = New-RingBitmap -Size 48 -OuterColor $it.Outer -InnerColor $it.Inner -IsAlert $it.IsAlert
            $b24 = New-RingBitmap -Size 24 -OuterColor $it.Outer -InnerColor $it.Inner -IsAlert $it.IsAlert
            $cg.DrawImage($b48, $x, 18, 48, 48)
            $cg.DrawImage($b24, $x + 58, 30, 24, 24)
            $cg.DrawString($it.Label, $font, $textLight, $x, 78)

            $cg.DrawImage($b48, $x, 128, 48, 48)
            $cg.DrawImage($b24, $x + 58, 140, 24, 24)
            $cg.DrawString($it.Label, $font, $textDark, $x, 188)
            $b48.Dispose()
            $b24.Dispose()
        }
        $font.Dispose()
        $textLight.Dispose()
        $textDark.Dispose()

        $canvas.Save($PreviewPng, [System.Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $cg.Dispose()
        $canvas.Dispose()
    }
    Write-Host ("Generated preview: " + $PreviewPng)
}
