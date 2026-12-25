# Times how quickly the engine answers with different things loaded. Each run is a tiny two-message chat that isn't saved.
param([int]$Rounds = 3)
$ErrorActionPreference = 'Stop'
$j = Split-Path (Split-Path $PSScriptRoot)
$exe = (Get-ChildItem "$env:USERPROFILE\.vscode\extensions\anthropic.claude-code-*\resources\native-binary\claude.exe" | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1).FullName
$base = "-p --input-format stream-json --output-format stream-json --verbose --include-partial-messages --permission-mode default --permission-prompt-tool stdio --disallowedTools AskUserQuestion EnterPlanMode EnterWorktree --no-session-persistence --append-system-prompt-file `"$j\about-j.md`""
$kinds = [ordered]@{ 'as now' = ''; 'no connectors' = ' --strict-mcp-config'; 'no connectors or skills' = ' --strict-mcp-config --disable-slash-commands' }

function Measure-Chat($name, $extra) {
    $si = New-Object Diagnostics.ProcessStartInfo $exe, ($base + $extra)
    $si.UseShellExecute = $false; $si.CreateNoWindow = $true; $si.RedirectStandardInput = $true; $si.RedirectStandardOutput = $true
    $si.WorkingDirectory = $env:USERPROFILE
    foreach ($k in @($si.EnvironmentVariables.Keys)) { if ($k -like 'claudecode*' -or $k -like 'claude_code_*') { $si.EnvironmentVariables.Remove($k) } }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $p = [Diagnostics.Process]::Start($si)
    # Like the app: no hidden marker at the start of the text, which the engine can't read.
    $in = New-Object IO.StreamWriter $p.StandardInput.BaseStream, (New-Object Text.UTF8Encoding $false); $in.AutoFlush = $true
    $last = ''
    try {
        $first = @(); $size = 0; $trouble = ''
        foreach ($turn in 1, 2) {
            if ($turn -eq 2) { $clock.Restart() } # the first reply includes starting up
            $got = $null
            $in.WriteLine('{"type":"user","message":{"role":"user","content":"Reply with just the word hello."}}')
            while ($true) {
                $read = $p.StandardOutput.ReadLineAsync()
                if (-not $read.Wait(20000)) { throw "$name : no answer in 20 seconds. Last heard: $last" }
                if ($null -eq $read.Result) { throw "$name : the engine closed. Last heard: $last" }
                $last = $read.Result.Substring(0, [Math]::Min(300, $read.Result.Length))
                if ($null -eq $got -and $read.Result.Contains('"text_delta"')) { $got = $clock.ElapsedMilliseconds }
                if ($read.Result.Contains('"type":"result"')) {
                    $r = $read.Result | ConvertFrom-Json
                    if ($r.is_error) { $trouble = $r.result }
                    $size = $r.usage.input_tokens + $r.usage.cache_read_input_tokens + $r.usage.cache_creation_input_tokens
                    break
                }
            }
            $first += $got
        }
        [pscustomobject]@{ Kind = $name; FirstReply = $first[0]; NextReply = $first[1]; Tokens = $size; Trouble = $trouble }
    } finally { try { $in.Close(); if (-not $p.WaitForExit(3000)) { $p.Kill() } } catch {} }
}

$all = foreach ($i in 1..$Rounds) { foreach ($k in $kinds.Keys) { Measure-Chat $k $kinds[$k] } }
$all | Format-Table -AutoSize | Out-String -Width 200
