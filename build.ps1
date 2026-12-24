$ErrorActionPreference = 'Stop'
$dir = $PSScriptRoot
Add-Type -AssemblyName System.Drawing

# --- Simge (exe ikonu): sprite'tan 256x256 PNG'li .ico üret ---
$sprite = @(
    "..########..",
    "..#E####E#..",
    "############",
    "############",
    "..########..",
    "..########..",
    "..#.#..#.#..",
    "..#.#..#.#.."
)
$s = 20
$bmp = New-Object System.Drawing.Bitmap 256, 256
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.Clear([System.Drawing.Color]::Transparent)
$body = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(217, 119, 87))
$eye  = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(28, 28, 28))
$ox = (256 - 12 * $s) / 2; $oy = (256 - 8 * $s) / 2
for ($r = 0; $r -lt 8; $r++) {
    for ($c = 0; $c -lt 12; $c++) {
        $ch = $sprite[$r][$c]
        if ($ch -eq '.') { continue }
        $b = if ($ch -eq 'E') { $eye } else { $body }
        $g.FillRectangle($b, $ox + $c * $s, $oy + $r * $s, $s, $s)
    }
}
$g.Dispose()
$ms = New-Object System.IO.MemoryStream
$bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
$png = $ms.ToArray()
$fs = [System.IO.File]::Create((Join-Path $dir 'icon.ico'))
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]1)          # header
$w.Write([byte]0); $w.Write([byte]0); $w.Write([byte]0); $w.Write([byte]0) # 256x256
$w.Write([uint16]1); $w.Write([uint16]32)                              # planes, bpp
$w.Write([uint32]$png.Length); $w.Write([uint32]22)                    # size, offset
$w.Write($png)
$w.Close()

# --- Derle ---
$out = if ($args.Count -gt 0) { $args[0] } else { "$dir\ClaudePet.exe" }
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /target:winexe /optimize+ /codepage:65001 `
    /win32icon:"$dir\icon.ico" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll /r:System.Web.Extensions.dll `
    /out:"$out" "$dir\ClaudePet.cs" "$dir\PetAnimation.cs"
if ($LASTEXITCODE -ne 0) { throw "Derleme başarısız" }
Write-Output "OK: $out"
