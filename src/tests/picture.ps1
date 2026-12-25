# Checks that a picture sent along with a message is really seen. Draws a made-up picture, sends it the way the app does, unsaved.
$ErrorActionPreference = 'Stop'
$t = "$env:TEMP\Icarus-test"; New-Item -ItemType Directory -Force $t | Out-Null
Add-Type -AssemblyName System.Drawing
$b = New-Object Drawing.Bitmap 400, 200; $g = [Drawing.Graphics]::FromImage($b); $g.Clear([Drawing.Color]::White)
$g.FillEllipse([Drawing.Brushes]::Purple, 20, 40, 120, 120); $g.DrawString('4817', (New-Object Drawing.Font 'Arial', 48), [Drawing.Brushes]::Black, 170, 60); $g.Dispose()
$b.Save("$t\seen.png", [Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
$exe = (Get-ChildItem "$env:USERPROFILE\.vscode\extensions\anthropic.claude-code-*\resources\native-binary\claude.exe" | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1).FullName
Get-ChildItem env: | Where-Object { $_.Name -like 'claudecode*' -or $_.Name -like 'claude_code_*' } | ForEach-Object { Remove-Item "env:$($_.Name)" }
$m = @{ type = 'user'; message = @{ role = 'user'; content = @(
    @{ type = 'image'; source = @{ type = 'base64'; media_type = 'image/png'; data = [Convert]::ToBase64String([IO.File]::ReadAllBytes("$t\seen.png")) } },
    @{ type = 'text'; text = 'Which number and which colour shape are in the picture? Answer in five words, without using tools.' }) } }
[IO.File]::WriteAllText("$t\seen.json", ($m | ConvertTo-Json -Compress -Depth 8) + "`n", (New-Object Text.UTF8Encoding $false))
$p = Start-Process $exe '-p --input-format stream-json --output-format stream-json --verbose --strict-mcp-config --no-session-persistence' -PassThru -WindowStyle Hidden -WorkingDirectory $t -RedirectStandardInput "$t\seen.json" -RedirectStandardOutput "$t\seen.txt" -RedirectStandardError "$t\seen.err"
$null = $p.Handle
if (-not $p.WaitForExit(60000)) { $p.Kill(); 'WRONG: took too long'; exit 1 }
$r = Get-Content "$t\seen.txt" -Encoding UTF8 | Where-Object { $_.Contains('"type":"result"') } | ConvertFrom-Json
if ($r.result -match '4817' -and $r.result -match 'purple') { "ok    saw it: $($r.result)" } else { "WRONG: $($r.result)"; Get-Content "$t\seen.err"; exit 1 }
