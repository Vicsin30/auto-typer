$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$assetsDir = Join-Path $root 'assets'
if (-not (Test-Path -LiteralPath $assetsDir)) {
    New-Item -ItemType Directory -Path $assetsDir | Out-Null
}

$icoPath = Join-Path $assetsDir 'app.ico'
$srcPath = Join-Path $root 'src\Program.cs'
$outExe  = Join-Path $root '自动打字.exe'

Add-Type -AssemblyName System.Drawing

function New-KeyboardIcon {
    param([string]$Path)

    $size = 48
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.Clear([System.Drawing.Color]::Transparent)

        $bgBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 30, 64, 175))
        $keyBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 241, 245, 249))
        $accentBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 16, 185, 129))

        $g.FillRectangle($bgBrush, 2, 2, 44, 44)

        $penBorder = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 96, 165, 250), 2)
        $g.DrawRectangle($penBorder, 3, 3, 42, 42)
        $penBorder.Dispose()

        # Draw keycap grid
        for ($row = 0; $row -lt 2; $row++) {
            for ($col = 0; $col -lt 4; $col++) {
                $x = 8 + $col * 9
                $y = 11 + $row * 10
                $g.FillRectangle($keyBrush, $x, $y, 6, 7)
            }
        }
        # Spacebar / Enter accent
        $g.FillRectangle($accentBrush, 11, 32, 26, 6)

        $bgBrush.Dispose()
        $keyBrush.Dispose()
        $accentBrush.Dispose()
    }
    finally {
        $g.Dispose()
    }

    # Write 48x48 32-bit BMP-in-ICO
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)
    try {
        # ICONDIR
        $bw.Write([uint16]0)
        $bw.Write([uint16]1)
        $bw.Write([uint16]1)

        $imageSize = 40 + ($size * $size * 4) + ($size * 8)
        # ICONDIRENTRY
        $bw.Write([byte]$size)
        $bw.Write([byte]$size)
        $bw.Write([byte]0)
        $bw.Write([byte]0)
        $bw.Write([uint16]1)
        $bw.Write([uint16]32)
        $bw.Write([uint32]$imageSize)
        $bw.Write([uint32]22)

        # BITMAPINFOHEADER
        $bw.Write([uint32]40)
        $bw.Write([int32]$size)
        $bw.Write([int32]($size * 2))
        $bw.Write([uint16]1)
        $bw.Write([uint16]32)
        $bw.Write([uint32]0)
        $bw.Write([uint32]($size * $size * 4))
        $bw.Write([int32]0)
        $bw.Write([int32]0)
        $bw.Write([uint32]0)
        $bw.Write([uint32]0)

        # Bottom-up BGRA pixels
        for ($y = $size - 1; $y -ge 0; $y--) {
            for ($x = 0; $x -lt $size; $x++) {
                $c = $bmp.GetPixel($x, $y)
                $bw.Write([byte]$c.B)
                $bw.Write([byte]$c.G)
                $bw.Write([byte]$c.R)
                $bw.Write([byte]$c.A)
            }
        }

        # AND mask (48 rows * 8 bytes padded to DWORD)
        $mask = New-Object byte[] ($size * 8)
        $bw.Write($mask)

        $bw.Flush()
        [System.IO.File]::WriteAllBytes($Path, $ms.ToArray())
    }
    finally {
        $bw.Dispose()
        $ms.Dispose()
        $bmp.Dispose()
    }
}

Write-Host "Generating icon: $icoPath"
New-KeyboardIcon -Path $icoPath

$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) {
    $csc = 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path -LiteralPath $csc)) {
    throw "csc.exe not found under .NET Framework v4.0.30319"
}

Write-Host "Compiling $outExe using $csc ..."
& $csc /nologo /target:winexe /optimize+ /utf8output /platform:anycpu "/win32icon:$icoPath" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll "/out:$outExe" "$srcPath"
if ($LASTEXITCODE -ne 0) {
    throw "csc.exe failed with exit code $LASTEXITCODE"
}

$info = Get-Item -LiteralPath $outExe
Write-Host ("Build succeeded: {0} ({1:N0} bytes)" -f $info.FullName, $info.Length) -ForegroundColor Green
