# Times small coding jobs at different thinking levels and checks the work, to see whether a lighter level is quicker and just as good.
# Every job runs on throwaway copies in a temporary folder, with only the file tools switched on.
param([int]$Rounds = 2, [int]$AtOnce = 6, [string[]]$Levels = @('standard', 'medium', 'low'))
$ErrorActionPreference = 'Stop'
$j = Split-Path (Split-Path $PSScriptRoot)
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$exe = (Get-ChildItem "$env:USERPROFILE\.vscode\extensions\anthropic.claude-code-*\resources\native-binary\claude.exe" | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1).FullName
$t = Join-Path $env:TEMP ('Icarus-think-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $t | Out-Null
Get-ChildItem env: | Where-Object { $_.Name -like 'claudecode*' -or $_.Name -like 'claude_code_*' } | ForEach-Object { Remove-Item "env:$($_.Name)" }

$jobs = @{
    write = @{
        Ask = 'In Job.cs, finish Minutes(string). It turns a spoken length of time into whole minutes: "90 minutes", "2h 15m", "an hour and a half", "half an hour", "two hours", "1.5 hours", "an hour and 20 minutes". Ignore capitals and extra spaces. Number words go up to twelve. Return -1 if it is not a length of time. It must compile with the C# 5 compiler.'
        Code = "using System;`r`npublic static class Job`r`n{`r`n    public static int Minutes(string said)`r`n    {`r`n        throw new NotImplementedException();`r`n    }`r`n}`r`n"
        Check = 'using System; static class P { static int Main() { string[] q = { "90 minutes", "2h 15m", "an hour and a half", "half an hour", "two hours", "1.5 hours", "An  Hour and 20 minutes", "one minute", "banana", "" }; int[] a = { 90, 135, 90, 30, 120, 90, 80, 1, -1, -1 }; int bad = 0; for (int i = 0; i < q.Length; i++) { int r; try { r = Job.Minutes(q[i]); } catch { r = -999; } if (r != a[i]) { bad++; Console.WriteLine(q[i] + " gave " + r); } } return bad; } }'
    }
    fix = @{
        Ask = 'Sentences(string) in Job.cs has bugs: it splits numbers like "159.6 GB" in two, it loses the last sentence when there is no full stop at the end, and "Wait!!" comes out as two pieces. Fix it. Pieces should be trimmed, keep their punctuation, and never be empty. It must compile with the C# 5 compiler.'
        Code = "using System.Collections.Generic;`r`npublic static class Job`r`n{`r`n    public static List<string> Sentences(string text)`r`n    {`r`n        List<string> all = new List<string>(); int from = 0;`r`n        for (int i = 0; i < text.Length; i++)`r`n            if (text[i] == '.' || text[i] == '!' || text[i] == '?')`r`n            {`r`n                all.Add(text.Substring(from, i - from + 1));`r`n                from = i + 1;`r`n            }`r`n        return all;`r`n    }`r`n}`r`n"
        Check = 'using System; static class P { static int Main() { string[] q = { "It is 159.6 GB. Move it?", "Wait!! Stop now", "", "  Hi.  ", "Really?! Yes.", "No end" }; string[] a = { "It is 159.6 GB.|Move it?", "Wait!!|Stop now", "", "Hi.", "Really?!|Yes.", "No end" }; int bad = 0; for (int i = 0; i < q.Length; i++) { string r; try { r = string.Join("|", Job.Sentences(q[i])); } catch (Exception x) { r = x.Message; } if (r != a[i]) { bad++; Console.WriteLine(q[i] + " gave " + r); } } return bad; } }'
    }
    change = @{ Ask = 'This folder holds the code of a small desktop app. Make two changes: the window must not be allowed to get narrower than 460, and the time after a spoken exchange in which the wake name is not needed (12 seconds now) should be 15 seconds everywhere it is set.' }
}

function Start-Job2($kind, $level, $round) {
    $d = "$t\$kind-$level-$round"; New-Item -ItemType Directory "$d\work" | Out-Null
    if ($kind -eq 'change') { Copy-Item "$j\src\*.cs" "$d\work" } else { [IO.File]::WriteAllText("$d\work\Job.cs", $jobs[$kind].Code) }
    [IO.File]::WriteAllText("$d\ask.txt", $jobs[$kind].Ask)
    $a = "-p --output-format json --no-session-persistence --strict-mcp-config --permission-mode acceptEdits --tools Read,Edit,Write,Grep,Glob --append-system-prompt-file `"$j\about-j.md`""
    if ($level -ne 'standard') { $a += " --effort $level" }
    $p = Start-Process $exe $a -PassThru -WindowStyle Hidden -WorkingDirectory "$d\work" -RedirectStandardInput "$d\ask.txt" -RedirectStandardOutput "$d\out.json" -RedirectStandardError "$d\err.txt"
    $null = $p.Handle
    [pscustomobject]@{ Kind = $kind; Level = $level; Dir = $d; P = $p; Began = Get-Date }
}

function Test-Work($r) {
    $w = "$($r.Dir)\work"
    if ($r.Kind -eq 'change') {
        $app = [IO.File]::ReadAllText("$w\J.cs")
        $ok = $app -match 'MinWidth = 460;' -and $app -notmatch 'AddSeconds\(12\)' -and ([regex]::Matches($app, 'AddSeconds\(15\)')).Count -eq 3 -and $app -match 'AddSeconds\(4\)' -and $app -match 'AddSeconds\(8\)'
        $sma = (Get-ChildItem "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\System.Management.Automation" -Recurse -Filter System.Management.Automation.dll | Select-Object -First 1).FullName
        $null = & "$fw\csc.exe" /nologo /target:winexe "/out:$($r.Dir)\a.exe" "/lib:$fw\WPF" /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll /r:UIAutomationTypes.dll /r:System.Xaml.dll /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:Microsoft.VisualBasic.dll "/r:$j\talk\toolkit-1.13.8\managed\lib\net45\sherpa-onnx.dll" "/r:$sma" "$w\J.cs" "$w\Look.cs" "$w\Chats.cs" "$w\Choices.cs" "$w\Jobs.cs" "$w\Extras.cs" "$w\Peek.cs" "$w\Ears.cs" "$w\Talk.cs"
        if ($LASTEXITCODE) { return 'does not build' }
        if ($ok) { return 'right' } else { return 'wrong change' }
    }
    [IO.File]::WriteAllText("$($r.Dir)\Check.cs", $jobs[$r.Kind].Check)
    $null = & "$fw\csc.exe" /nologo "/out:$($r.Dir)\a.exe" "$w\Job.cs" "$($r.Dir)\Check.cs"
    if ($LASTEXITCODE) { return 'does not build' }
    $c = Start-Process "$($r.Dir)\a.exe" -PassThru -WindowStyle Hidden -RedirectStandardOutput "$($r.Dir)\check.txt"
    $null = $c.Handle
    if (-not $c.WaitForExit(10000)) { $c.Kill(); return 'hangs' }
    if ($c.ExitCode) { return "$($c.ExitCode) wrong: " + ((Get-Content "$($r.Dir)\check.txt") -join '; ') }
    'right'
}

# Levels take turns, so a slow spell online doesn't land on just one of them.
$todo = New-Object Collections.Queue
foreach ($n in 1..$Rounds) { foreach ($k in 'write', 'fix', 'change') { foreach ($l in $Levels) { $todo.Enqueue(@($k, $l, $n)) } } }
$running = @(); $done = @()
while ($todo.Count -or $running.Count) {
    while ($todo.Count -and $running.Count -lt $AtOnce) { $x = $todo.Dequeue(); $running += Start-Job2 $x[0] $x[1] $x[2] }
    Start-Sleep -Milliseconds 200
    foreach ($r in @($running)) {
        if (-not $r.P.HasExited -and ((Get-Date) - $r.Began).TotalSeconds -gt 180) { $r.P.Kill(); $r.P.WaitForExit() }
        if ($r.P.HasExited) { $done += $r; $running = @($running | Where-Object { $_ -ne $r }) }
    }
}
$all = foreach ($r in $done) {
    $o = $null; try { $o = [IO.File]::ReadAllText("$($r.Dir)\out.json") | ConvertFrom-Json } catch {}
    if ($null -eq $o -or $o.is_error) { [pscustomobject]@{ Job = $r.Kind; Level = $r.Level; Seconds = $null; Steps = $null; Words = $null; Work = 'FAILED: ' + $o.result + (Get-Content "$($r.Dir)\err.txt" -Raw) }; continue }
    [pscustomobject]@{ Job = $r.Kind; Level = $r.Level; Seconds = [math]::Round($o.duration_ms / 1000, 1); Steps = $o.num_turns; Words = $o.usage.output_tokens; Work = Test-Work $r; Model = ($o.modelUsage.PSObject.Properties.Name -join ',') }
}
$all | Sort-Object Job, Level | Format-Table -AutoSize -Wrap | Out-String -Width 200
foreach ($l in $Levels) {
    $s = @($all | Where-Object { $_.Level -eq $l })
    "$l : average $([math]::Round(($s | Measure-Object Seconds -Average).Average, 1)) s, right $(@($s | Where-Object { $_.Work -eq 'right' }).Count) of $($s.Count)"
}
"Folder: $t"
