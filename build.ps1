# Builds dist\PCCheckup-<edition>.exe for each edition in this folder, and runs its tests.
# Editions share src\Core and src\App. Each adds its own folder, such as src\Personal.
# Needs only the compiler included with Windows (no SDK or downloads).
param(
    [ValidateSet('Personal', 'Enterprise')][string[]]$Edition = @('Personal', 'Enterprise' | Where-Object { Test-Path (Join-Path $PSScriptRoot "src\$_") }),
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$build = Join-Path $root 'build'
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $build, $dist | Out-Null

# Create the program's icon.
Add-Type -AssemblyName System.Drawing
$iconPath = Join-Path $build 'app.ico'
$sizes = 16, 32, 48, 256
$images = foreach ($size in $sizes) {
    $bmp = New-Object Drawing.Bitmap $size, $size
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $brush = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(0, 84, 166))
    $g.FillEllipse($brush, 0, 0, $size - 1, $size - 1)
    $pen = New-Object Drawing.Pen ([Drawing.Color]::White), ($size / 8)
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $g.DrawLines($pen, [Drawing.PointF[]]@(
        (New-Object Drawing.PointF ($size * .28), ($size * .52)),
        (New-Object Drawing.PointF ($size * .44), ($size * .68)),
        (New-Object Drawing.PointF ($size * .72), ($size * .34))))
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    ,$ms.ToArray()
}
$fs = [IO.File]::Create($iconPath)
$w = New-Object IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$images[$i].Length); $w.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($image in $images) { $w.Write($image) }
$w.Close()

$refs = 'System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll',
        'System.Management.dll', 'System.ServiceProcess.dll', 'System.Runtime.Serialization.dll',
        'System.Xml.dll', 'Microsoft.CSharp.dll' | ForEach-Object { "/reference:$_" }
# Windows notifications. These descriptions of the Windows APIs are included with Windows 10 and 11.
$framework = Split-Path $csc
$winmd = Join-Path $env:WINDIR 'System32\WinMetadata'
$refs += foreach ($file in 'Windows.Foundation.winmd', 'Windows.Data.winmd', 'Windows.UI.winmd') { "/reference:$(Join-Path $winmd $file)" }
$refs += foreach ($file in 'System.Runtime.dll', 'System.Runtime.WindowsRuntime.dll', 'System.Runtime.InteropServices.WindowsRuntime.dll') { "/reference:$(Join-Path $framework $file)" }
$common = @('/nologo', '/optimize+', '/platform:anycpu', '/warnaserror-') + $refs
$core = Get-ChildItem (Join-Path $root 'src\Core\*.cs') | ForEach-Object FullName
$app = Get-ChildItem (Join-Path $root 'src\App\*.cs') | ForEach-Object FullName

$manifest = Join-Path $root 'app.manifest'

foreach ($name in $Edition) {
    $own = @(Get-ChildItem (Join-Path $root "src\$name\*.cs") | ForEach-Object FullName)

    $exe = Join-Path $dist "PCCheckup-$name.exe"
    & $csc @common '/target:winexe' "/out:$exe" "/win32icon:$iconPath" "/win32manifest:$manifest" @core @app @own
    if ($LASTEXITCODE -ne 0) { throw "$name build failed" }
    Write-Host "Built $exe ($([math]::Round((Get-Item $exe).Length / 1KB)) KB)"

    if ($SkipTests) { continue }

    $tests = Join-Path $build "PCCheckup.Tests-$name.exe"
    $testFiles = 'Tests.cs', "Tests.$name.cs" | ForEach-Object { Join-Path $root "tests\$_" }
    & $csc @common '/reference:System.Web.Extensions.dll' '/target:exe' "/out:$tests" '/main:PCCheckup.Tests.TestProgram' "/win32manifest:$manifest" @core @app @own @testFiles
    if ($LASTEXITCODE -ne 0) { throw "$name test build failed" }
    & $tests
    if ($LASTEXITCODE -ne 0) { throw "$name tests failed" }
}
