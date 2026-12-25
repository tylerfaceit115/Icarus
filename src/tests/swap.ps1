# Checks that the app swaps itself for a new version, and stays put if the new one is broken.
# Uses the J-new.exe built by update.ps1 -CheckOnly, minimised, in folders of its own. Both cases run at once.
param([string]$Tag = '')
$ErrorActionPreference = 'Stop'
$j = Split-Path (Split-Path $PSScriptRoot); $root = "$env:TEMP\Icarus-swap$Tag"
function Get-Copy($dir) { @(Get-Process J -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dir\*" }) }
$cases = foreach ($n in 'good', 'broken') {
    $d = "$root\$n"; New-Item -ItemType Directory -Force $d | Out-Null; 'start' | Set-Content "$d\swap-log.txt"
    Get-Copy $d | Stop-Process -Force -Confirm:$false
    Copy-Item "$j\J-new.exe" "$d\J.exe" -Force; Copy-Item "$j\about-j.md" $d -Force; (Get-Item "$d\J.exe").LastWriteTimeUtc = [datetime]'2026-01-01'
    'off' | Set-Content "$d\ears-off.txt"; 'off' | Set-Content "$d\voice-off.txt"
    $p = Start-Process "$d\J.exe" '--after 999999 60 60 720 900 Minimized 0 behind' -PassThru; $null = $p.Handle
    [pscustomobject]@{ Name = $n; Dir = $d; P = $p }
}
Start-Sleep 4 # let both open
foreach ($c in $cases) {
    "$($c.Name): started $(-not $c.P.HasExited)"
    $old = "$($c.Dir)\J-was-$($c.P.Id).exe"; Rename-Item "$($c.Dir)\J.exe" $old
    if ($c.Name -eq 'good') { Copy-Item "$j\J-new.exe" "$($c.Dir)\J.exe" } else { 'not a program' | Set-Content "$($c.Dir)\J.exe" }
}
$bad = 0; $good, $broken = $cases
$gone = $good.P.WaitForExit(30000); Start-Sleep 3
$now = Get-Copy $good.Dir
if ($gone -and $now.Count -eq 1 -and $now[0].Id -ne $good.P.Id) { 'ok    swapped itself for the new version' } else { $bad++; "WRONG old gone: $gone, running now: $($now.Count)" }
if (-not $broken.P.HasExited -and (Get-Copy $broken.Dir).Count -eq 1) { 'ok    stayed open when the new version was broken' } else { $bad++; 'WRONG closed for a broken version' }
foreach ($c in $cases) { Get-Copy $c.Dir | ForEach-Object { $null = $_.CloseMainWindow(); if (-not $_.WaitForExit(4000)) { Stop-Process $_ -Force -Confirm:$false } } }
if ($bad) { foreach ($c in $cases) { $c.Name; Get-Content "$($c.Dir)\swap-log.txt" } }
exit $bad