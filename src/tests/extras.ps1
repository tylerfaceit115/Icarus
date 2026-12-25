# Runs the app's own code against the real engine: the Usage and Plug-ins pages. Uses no tokens.
# Uses the checks built last by update.ps1 (run that with -CheckOnly first), from a folder of its own.
$ErrorActionPreference = 'Stop'
$t = "$env:TEMP\Icarus-extras"; New-Item -ItemType Directory -Force $t | Out-Null
Copy-Item "$env:TEMP\Icarus-test\TalkTest.exe" $t -Force
$p = Start-Process "$t\TalkTest.exe" 'extras' -PassThru -WindowStyle Hidden -RedirectStandardOutput "$t\live.txt" -RedirectStandardError "$t\live.err"
$null = $p.Handle
if (-not $p.WaitForExit(110000)) { $p.Kill(); 'WRONG: took too long' }
Get-Content "$t\live.txt", "$t\live.err"; "code $($p.ExitCode)"
exit $p.ExitCode
