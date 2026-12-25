# Builds Icarus, runs the checks side by side, and switches the new version on only if they all pass.
# The version in use is kept as the next free J-old-N.exe. The open app sees the new one and swaps itself over when it is next idle.
#   powershell -ExecutionPolicy Bypass -File update.ps1            build, check, switch on
#   powershell -ExecutionPolicy Bypass -File update.ps1 -CheckOnly build and check, change nothing in use
param([switch]$CheckOnly)
$ErrorActionPreference = 'Stop'
$j = Split-Path $PSScriptRoot
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$t = "$env:TEMP\Icarus-test"
New-Item -ItemType Directory -Force $t | Out-Null

$sma = (Get-ChildItem "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\System.Management.Automation" -Recurse -Filter System.Management.Automation.dll | Select-Object -First 1).FullName
$common = @('/nologo', '/optimize', "/lib:$fw\WPF", '/r:PresentationFramework.dll', '/r:PresentationCore.dll', '/r:WindowsBase.dll', '/r:UIAutomationTypes.dll',
    '/r:System.Xaml.dll', '/r:System.Web.Extensions.dll', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:Microsoft.VisualBasic.dll', "/r:$j\talk\toolkit-1.13.8\managed\lib\net45\sherpa-onnx.dll", "/r:$sma")
$src = 'J', 'Look', 'Chats', 'Choices', 'Jobs', 'Extras', 'Peek', 'Ears', 'Talk' | ForEach-Object { "$j\src\$_.cs" }

& "$fw\csc.exe" $common /target:winexe "/out:$j\J-new.exe" "/win32icon:$j\src\j.ico" $src
if ($LASTEXITCODE) { 'NOT switched on: the app did not build'; exit 1 }
& "$fw\csc.exe" $common /target:exe /main:TalkTest "/out:$t\TalkTest.exe" $src "$j\src\tests\TalkTest.cs"
if ($LASTEXITCODE) { 'NOT switched on: the checks did not build'; exit 1 }

$runs = foreach ($a in 'rules', 'looking', "sizes `"$t`"", "pictures `"$t`"", 'hearing 26', 'history') {
    $n = $a.Split(' ')[0]
    $p = Start-Process "$t\TalkTest.exe" $a -PassThru -WindowStyle Hidden -RedirectStandardOutput "$t\$n.txt" -RedirectStandardError "$t\$n.err"
    $null = $p.Handle # keeps the exit code readable
    [pscustomobject]@{ Name = $n; P = $p }
}
$fail = $false
foreach ($r in $runs) {
    if (-not $r.P.WaitForExit(90000)) { $r.P.Kill(); $fail = $true; "$($r.Name): took too long"; continue }
    $out = @(Get-Content "$t\$($r.Name).txt")
    "$($r.Name): code $($r.P.ExitCode), $(@($out -like 'ok *').Count) ok"
    if ($r.Name -eq 'history') { $out } else { $out -like 'again *' }
    if ($r.P.ExitCode) { $fail = $true; $out -notlike 'ok *'; Get-Content "$t\$($r.Name).err" }
}
if ($fail) { 'NOT switched on: a check failed'; exit 1 }
if ($CheckOnly) { 'All passed. Not switched on, as asked (J-new.exe is ready)'; exit 0 }

$n = 2; while (Test-Path "$j\J-old-$n.exe") { $n++ }
Rename-Item "$j\J.exe" "J-old-$n.exe"
try { Rename-Item "$j\J-new.exe" 'J.exe' } catch { Rename-Item "$j\J-old-$n.exe" 'J.exe'; throw }
"Switched on. The app swaps itself over when it is next idle. The version before is J-old-$n.exe"
