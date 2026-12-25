# Rebuilds J.exe and jhands.exe from src\ with the compiler built into Windows. Close J first.
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$ico = Join-Path $here 'src\j.ico'

if (-not (Test-Path $ico)) {
    # J's face as a 256px icon (an .ico file may simply wrap one PNG).
    Add-Type -AssemblyName System.Drawing
    $bmp = New-Object Drawing.Bitmap 256, 256
    $g = [Drawing.Graphics]::FromImage($bmp); $g.SmoothingMode = 'AntiAlias'
    function Add-Round($hex, $x, $y, $w, $h, $r) {
        $p = New-Object Drawing.Drawing2D.GraphicsPath; $d = 2 * $r
        $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
        $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90); $p.CloseFigure()
        $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml($hex))), $p)
    }
    Add-Round '#D9482B' 12 12 232 232 62
    Add-Round '#F6EFE0' 42 66 172 112 40
    Add-Round '#1D2B26' 84 94 24 54 12
    Add-Round '#1D2B26' 148 94 24 54 12
    $g.Dispose()
    $ms = New-Object IO.MemoryStream; $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $png = $ms.ToArray()
    $w = New-Object IO.BinaryWriter ([IO.File]::Create($ico))
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]1)
    $w.Write([byte[]](0, 0, 0, 0)); $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$png.Length); $w.Write([uint32]22)
    $w.Write($png); $w.Close()
}

& "$fw\csc.exe" /nologo /optimize /target:exe "/out:$here\jhands.exe" "/win32icon:$ico" /r:System.Drawing.dll /r:System.Windows.Forms.dll "$here\src\jhands.cs"
if ($LASTEXITCODE) { throw 'jhands.exe did not build' }
& "$fw\csc.exe" /nologo /optimize /target:winexe "/out:$here\J.exe" "/win32icon:$ico" "/lib:$fw\WPF" /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll /r:UIAutomationTypes.dll /r:System.Xaml.dll /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:Microsoft.VisualBasic.dll "/r:$here\talk\toolkit-1.13.8\managed\lib\net45\sherpa-onnx.dll" "/r:$((Get-ChildItem "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\System.Management.Automation" -Recurse -Filter System.Management.Automation.dll | Select-Object -First 1).FullName)" "$here\src\J.cs" "$here\src\Look.cs" "$here\src\Chats.cs" "$here\src\Choices.cs" "$here\src\Jobs.cs" "$here\src\Extras.cs" "$here\src\Peek.cs" "$here\src\Ears.cs" "$here\src\Talk.cs"
if ($LASTEXITCODE) { throw 'J.exe did not build' }
'Built J.exe and jhands.exe'
