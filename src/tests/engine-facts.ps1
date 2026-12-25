# Checks the engine features the app leans on: choosing a model and thinking level, and going back to an earlier message.
# Runs in a temporary folder, so none of it shows up in History.
param([string]$Part)
$ErrorActionPreference = 'Stop'
$t = "$env:TEMP\Icarus-facts"; New-Item -ItemType Directory -Force $t | Out-Null
$exe = (Get-ChildItem "$env:USERPROFILE\.vscode\extensions\anthropic.claude-code-*\resources\native-binary\claude.exe" | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1).FullName
if (-not $Part) {
    $runs = foreach ($c in 'opus', 'sonnet', 'haiku', 'fable', 'effort', 'back') {
        $p = Start-Process powershell "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Part $c" -PassThru -WindowStyle Hidden -RedirectStandardOutput "$t\$c.txt" -RedirectStandardError "$t\$c.err"
        $null = $p.Handle; [pscustomobject]@{ Name = $c; P = $p }
    }
    foreach ($r in $runs) { if (-not $r.P.WaitForExit(80000)) { $r.P.Kill() }; "== $($r.Name)"; Get-Content "$t\$($r.Name).txt", "$t\$($r.Name).err" }
    exit 0
}
Get-ChildItem env: | Where-Object { $_.Name -like 'claudecode*' -or $_.Name -like 'claude_code_*' } | ForEach-Object { Remove-Item "env:$($_.Name)" }
$n = 0
function Send-One($text, $more) {
    $script:n++; $f = "$t\$Part-$script:n"
    [IO.File]::WriteAllText("$f.in", (@{ type = 'user'; message = @{ role = 'user'; content = $text } } | ConvertTo-Json -Compress -Depth 5) + "`n", (New-Object Text.UTF8Encoding $false))
    $p = Start-Process $exe "-p --input-format stream-json --output-format stream-json --verbose --strict-mcp-config $more" -PassThru -WindowStyle Hidden -WorkingDirectory $t -RedirectStandardInput "$f.in" -RedirectStandardOutput "$f.out" -RedirectStandardError "$f.err"
    $null = $p.Handle; if (-not $p.WaitForExit(40000)) { $p.Kill() }
    $all = @(Get-Content "$f.out" -Encoding UTF8 | ForEach-Object { $_ | ConvertFrom-Json })
    $r = $all | Where-Object { $_.type -eq 'result' } | Select-Object -Last 1
    [pscustomobject]@{ Text = $r.result; Bad = $r.is_error; Session = $r.session_id; Models = ($r.modelUsage.PSObject.Properties.Name -join ','); Last = ($all | Where-Object { $_.type -eq 'assistant' } | Select-Object -Last 1).uuid; Errors = (Get-Content "$f.err" -Raw) }
}
if ($Part -eq 'effort') { foreach ($e in 'low', 'high', 'max') { $r = Send-One 'Say hello.' "--no-session-persistence --effort $e"; "$e : bad=$($r.Bad) $($r.Text) $($r.Errors)" } }
elseif ($Part -eq 'back') {
    $a = Send-One 'Remember the word apple. Reply OK.' ''
    $b = Send-One 'Also remember the word banana. Reply OK.' "--resume $($a.Session)"
    "first session $($a.Session), second $($b.Session), first answer id $($a.Last)"
    $c = Send-One 'List every word I asked you to remember, nothing else.' "--resume $($a.Session) --resume-session-at $($a.Last) --fork-session"
    "went back: $($c.Text) | new session $($c.Session) | bad=$($c.Bad) $($c.Errors)"
    $d = Send-One 'List every word I asked you to remember, nothing else.' "--resume $($a.Session)"
    "original still whole: $($d.Text)"
}
else { $r = Send-One 'Say hello.' "--no-session-persistence --model $Part"; "bad=$($r.Bad) models=$($r.Models) text=$($r.Text) $($r.Errors)" }
