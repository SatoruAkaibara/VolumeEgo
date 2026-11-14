param([switch]$Test, [switch]$TestAudioSwitch)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$buildDir = Join-Path $root 'build'
$distDir = Join-Path $root 'dist'
New-Item -ItemType Directory -Force -Path $buildDir, $distDir | Out-Null
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw 'This build requires 64-bit Windows with .NET Framework 4.8.' }

# Draw a scalable native icon. No downloaded assets or build dependencies.
Add-Type -AssemblyName System.Drawing
$iconImages = @()
foreach ($size in @(16, 24, 32, 48, 64, 128, 256)) {
    $bitmap = New-Object System.Drawing.Bitmap($size, $size)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $graphics.ScaleTransform($size / 64.0, $size / 64.0)
    $graphics.Clear([System.Drawing.Color]::Transparent)
    $shape = New-Object System.Drawing.Drawing2D.GraphicsPath
    $shape.AddArc(1, 1, 24, 24, 180, 90); $shape.AddArc(39, 1, 24, 24, 270, 90)
    $shape.AddArc(39, 39, 24, 24, 0, 90); $shape.AddArc(1, 39, 24, 24, 90, 90); $shape.CloseFigure()
    $mint = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(140, 235, 208))
    $dark = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(18, 55, 45))
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(18, 55, 45), 3.5)
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $graphics.FillPath($mint, $shape)
    $points = [System.Drawing.PointF[]]@([System.Drawing.PointF]::new(14, 26), [System.Drawing.PointF]::new(23, 26), [System.Drawing.PointF]::new(33, 18), [System.Drawing.PointF]::new(33, 46), [System.Drawing.PointF]::new(23, 38), [System.Drawing.PointF]::new(14, 38))
    $graphics.FillPolygon($dark, $points)
    $graphics.DrawArc($pen, 29, 23, 17, 18, -55, 110)
    $graphics.DrawArc($pen, 25, 15, 31, 34, -52, 104)
    $memory = New-Object System.IO.MemoryStream
    $bitmap.Save($memory, [System.Drawing.Imaging.ImageFormat]::Png)
    $iconImages += ,@($size, $memory.ToArray())
    $memory.Dispose(); $pen.Dispose(); $mint.Dispose(); $dark.Dispose(); $shape.Dispose(); $graphics.Dispose(); $bitmap.Dispose()
}
$iconPath = Join-Path $buildDir 'App.ico'
$iconStream = [System.IO.File]::Create($iconPath)
$writer = New-Object System.IO.BinaryWriter($iconStream)
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$iconImages.Count)
$offset = 6 + 16 * $iconImages.Count
foreach ($entry in $iconImages) {
    $dimension = if ($entry[0] -eq 256) { 0 } else { $entry[0] }
    $writer.Write([byte]$dimension); $writer.Write([byte]$dimension); $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32); $writer.Write([uint32]$entry[1].Length); $writer.Write([uint32]$offset)
    $offset += $entry[1].Length
}
foreach ($entry in $iconImages) { $writer.Write([byte[]]$entry[1]) }
$writer.Dispose(); $iconStream.Dispose()

$references = @('System.dll', 'System.Core.dll', 'System.Runtime.Serialization.dll', 'System.Xml.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'WPF\WindowsBase.dll', 'WPF\PresentationCore.dll', 'WPF\PresentationFramework.dll', 'System.Xaml.dll') | ForEach-Object { '/reference:' + (Join-Path $framework $_) }
$appExe = Join-Path $distDir 'VolumeEgo.exe'
$sources = @('App.cs', 'Audio.cs', 'Settings.cs', 'Native.cs', 'SelfTests.cs', 'AssemblyInfo.cs') | ForEach-Object { Join-Path $root "src\$_" }
$common = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/warnaserror+', ('/win32manifest:' + (Join-Path $root 'src\app.manifest')), ('/win32icon:' + $iconPath))
& $compiler @common @references "/out:$appExe" ('/resource:' + (Join-Path $root 'src\MainWindow.xaml') + ',MainWindow.xaml') "/resource:$iconPath,App.ico" @sources
if ($LASTEXITCODE -ne 0) { throw 'App compilation failed.' }
Copy-Item -LiteralPath (Join-Path $root 'src\App.config') -Destination ($appExe + '.config') -Force
$setupExe = Join-Path $distDir 'VolumeEgo.Setup.exe'
& $compiler @common @references ('/reference:' + (Join-Path $framework 'Microsoft.CSharp.dll')) "/out:$setupExe" "/resource:$appExe,VolumeEgo.exe" "/resource:$appExe.config,VolumeEgo.exe.config" "/resource:$iconPath,App.ico" (Join-Path $root 'src\Installer.cs') (Join-Path $root 'src\AssemblyInfo.cs')
if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }
Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination (Join-Path $distDir 'README.md') -Force
if ($Test -or $TestAudioSwitch) {
    $testArgs = @('--self-test')
    if ($TestAudioSwitch) { $testArgs += '--test-audio-switch' }
    $process = Start-Process -FilePath $appExe -ArgumentList $testArgs -PassThru -Wait -WindowStyle Hidden
    Get-Content -LiteralPath (Join-Path $distDir 'test-results.txt')
    if ($process.ExitCode -ne 0) { throw 'Verification failed.' }
}
Write-Output "Ready: $setupExe"
