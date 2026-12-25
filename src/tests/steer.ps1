# What the engine does when a new message arrives in the middle of a job. Runs every case side by side in tiny unsaved chats.
#   as-now   : a message sent the ordinary way while a 25 second command runs
#   command  : the same, marked "now"
#   writing  : marked "now" while a long answer is being written
#   asking   : marked "now" while a permission request is waiting
param([string]$Case)
$ErrorActionPreference = 'Stop'
#   stop     : Stop pressed while a message is waiting; neither the job nor the message should carry on
$cases = 'as-now', 'command', 'writing', 'asking', 'stop'
$t = "$env:TEMP\Icarus-test"
if (-not $Case) {
    New-Item -ItemType Directory -Force $t | Out-Null
    $runs = foreach ($c in $cases) {
        $p = Start-Process powershell "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Case $c" -PassThru -WindowStyle Hidden -RedirectStandardOutput "$t\steer-$c.txt" -RedirectStandardError "$t\steer-$c.err"
        $null = $p.Handle; [pscustomobject]@{ Name = $c; P = $p }
    }
    foreach ($r in $runs) {
        if (-not $r.P.WaitForExit(80000)) { $r.P.Kill(); "$($r.Name): took too long" }
        "===== $($r.Name)"; Get-Content "$t\steer-$($r.Name).txt", "$t\steer-$($r.Name).err"
    }
    exit 0
}

$j = Split-Path (Split-Path $PSScriptRoot)
$exe = (Get-ChildItem "$env:USERPROFILE\.vscode\extensions\anthropic.claude-code-*\resources\native-binary\claude.exe" | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1).FullName
$si = New-Object Diagnostics.ProcessStartInfo $exe, "-p --input-format stream-json --output-format stream-json --verbose --include-partial-messages --permission-mode default --permission-prompt-tool stdio --disallowedTools AskUserQuestion EnterPlanMode EnterWorktree --strict-mcp-config --no-session-persistence --append-system-prompt-file `"$j\about-j.md`""
$si.UseShellExecute = $false; $si.CreateNoWindow = $true; $si.RedirectStandardInput = $true; $si.RedirectStandardOutput = $true; $si.WorkingDirectory = $env:USERPROFILE
foreach ($k in @($si.EnvironmentVariables.Keys)) { if ($k -like 'claudecode*' -or $k -like 'claude_code_*') { $si.EnvironmentVariables.Remove($k) } }
$p = [Diagnostics.Process]::Start($si)
$in = New-Object IO.StreamWriter $p.StandardInput.BaseStream, (New-Object Text.UTF8Encoding $false); $in.AutoFlush = $true
$clock = [Diagnostics.Stopwatch]::StartNew()
function Write-Step($s) { "$([math]::Round($clock.ElapsedMilliseconds / 1000, 1).ToString('0.0'))s  $s" }
function Send-Text($text, [bool]$now) {
    $m = [ordered]@{ type = 'user'; message = @{ role = 'user'; content = $text } }
    $m.uuid = [Guid]::NewGuid().ToString()
    if ($now) { $m.priority = 'now'; $m.origin = @{ kind = 'human' } }
    $in.WriteLine(($m | ConvertTo-Json -Compress -Depth 5))
}
try {
    if ($Case -eq 'writing') { Send-Text 'Write a 900 word story about a lighthouse. Use no tools.' $false }
    else { Send-Text 'This is a test. With the PowerShell tool run exactly this command in the foreground: ping -n 26 127.0.0.1    When it ends, reply "finished".' $false }
    $sendAt = $null; $sent = $false; $text = ''; $results = 0; $endBy = 70
    $read = $p.StandardOutput.ReadLineAsync()
    while ($clock.Elapsed.TotalSeconds -lt $endBy) {
        if ($null -ne $sendAt -and -not $sent -and $clock.Elapsed.TotalSeconds -ge $sendAt) {
            $sent = $true; Send-Text 'Change of plan: forget that, and stop it if it is still going. Just reply with the word banana.' ($Case -ne 'as-now' -and $Case -ne 'stop'); Write-Step '>>> NEW MESSAGE SENT'
            if ($Case -eq 'stop') { $in.WriteLine('{"type":"control_request","request_id":"j1","request":{"subtype":"interrupt","cancel_queued":true}}'); Write-Step '>>> STOP PRESSED' }
        }
        if (-not $read.Wait(100)) { continue }
        $line = $read.Result; if ($null -eq $line) { Write-Step 'engine closed'; break }
        $read = $p.StandardOutput.ReadLineAsync()
        $d = $line | ConvertFrom-Json
        if ($d.type -eq 'stream_event') {
            if ($d.event.type -eq 'message_start') { Write-Step 'starts replying' }
            if ($d.event.delta.type -eq 'text_delta') {
                if ($text.Length -eq 0) { Write-Step 'first words' }
                $text += $d.event.delta.text
                if ($Case -eq 'writing' -and $null -eq $sendAt -and $text.Length -gt 300) { $sendAt = $clock.Elapsed.TotalSeconds }
            }
            if ($d.event.type -eq 'message_stop' -and $text) { Write-Step ('said: ' + $text.Substring(0, [math]::Min(120, $text.Length)).Replace("`n", ' ')); $text = '' }
        }
        elseif ($d.type -eq 'control_request') {
            Write-Step "asks to use $($d.request.tool_name): $($d.request.input | ConvertTo-Json -Compress)"
            if ($Case -eq 'asking' -and $null -eq $sendAt) { $sendAt = $clock.Elapsed.TotalSeconds + 2 }
            else {
                $in.WriteLine((@{ type = 'control_response'; response = @{ subtype = 'success'; request_id = $d.request_id; response = @{ behavior = 'allow'; updatedInput = $d.request.input } } } | ConvertTo-Json -Compress -Depth 9))
                if ($null -eq $sendAt) { $sendAt = $clock.Elapsed.TotalSeconds + 3 }
            }
        }
        elseif ($d.type -eq 'assistant') { foreach ($c in $d.message.content) { if ($c.type -eq 'tool_use') { Write-Step "tool: $($c.name) $($c.input | ConvertTo-Json -Compress)" } } }
        elseif ($d.type -eq 'user') { Write-Step ('user line: ' + $line.Substring(0, [math]::Min(420, $line.Length))) }
        elseif ($d.type -eq 'result') {
            Write-Step "RESULT subtype=$($d.subtype) is_error=$($d.is_error) terminal=$($d.terminal_reason) text=$($d.result)"; $results++
            if ($sent) { $endBy = [math]::Min($endBy, $clock.Elapsed.TotalSeconds + 6) }
        }
        elseif ($d.type -eq 'system' -and $d.subtype -eq 'init') { if ($clock.Elapsed.TotalSeconds -lt 20 -and -not $sent) { Write-Step "init $($d.claude_code_version) $($d.capabilities -join ',')" } else { Write-Step 'init again' } }
        else { Write-Step ("$($d.type) $($d.subtype): " + $line.Substring(0, [math]::Min(260, $line.Length))) }
    }
} finally { try { $in.Close(); if (-not $p.WaitForExit(3000)) { $p.Kill() } } catch {} }
