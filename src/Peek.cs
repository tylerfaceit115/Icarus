// Decides whether a PowerShell command only looks at things. The user has said looking never needs their okay.
// Everything here is a list of what is allowed: anything not recognised means "ask".
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management.Automation.Language;
using System.Text.RegularExpressions;

// Everything about what Icarus may do without asking lives in this file, and changing this file always asks.
partial class HouseWindow
{
    bool NoNeedToAsk(Ask a)
    {
        if (Guarded(a)) return false;
        return a.Scope != null && trusted.Contains(a.Scope) || OwnFile(a) || OwnUpdate(a) || OwnTest(a) || TheWeb(a) || JustLooking(a) || order != null && Order66.Covers(a, order);
    }

    // My own program and rules, Claude's settings and startup items can't be covered by "allow edits for this chat".
    bool Sensitive(string file)
    {
        string full;
        try { full = Path.GetFullPath(file); } catch { return true; }
        return !Path.IsPathRooted(file) || full.StartsWith(@"\\") || full.StartsWith(house + "\\", StringComparison.OrdinalIgnoreCase)
            || full.IndexOf(@"\.claude", StringComparison.OrdinalIgnoreCase) >= 0
            || full.IndexOf(@"\Startup\", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    // The full path of the file an edit is for, or null if this isn't an edit or the path is odd.
    static string Target(Ask a)
    {
        if (a.Tool != "Write" && a.Tool != "Edit") return null;
        string file = Json.Str(a.Input, "file_path");
        try { return Path.IsPathRooted(file) ? Path.GetFullPath(file) : null; } catch { return null; }
    }

    static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

    // This file, and the Order 66 and House rules parts of about-j.md: a change here always gets its own yes.
    bool Guarded(Ask a)
    {
        string file = Target(a);
        return file != null && (Same(file, Path.Combine(house, @"src\Peek.cs")) || Same(file, Path.Combine(house, "about-j.md")) && !KeepsRules(a, file));
    }

    static bool KeepsRules(Ask a, string file)
    {
        try
        {
            string before = File.ReadAllText(file).Replace("\r\n", "\n"), after;
            if (a.Tool == "Write") after = Json.Str(a.Input, "content").Replace("\r\n", "\n");
            else
            {
                string old = Json.Str(a.Input, "old_string").Replace("\r\n", "\n"), now = Json.Str(a.Input, "new_string").Replace("\r\n", "\n");
                int at = old.Length == 0 ? -1 : before.IndexOf(old, StringComparison.Ordinal);
                if (at < 0) return false;
                after = Json.Get(a.Input, "replace_all") as bool? == true ? before.Replace(old, now) : before.Substring(0, at) + now + before.Substring(at + old.Length);
            }
            string rules = RulesIn(before);
            return rules != null && rules == RulesIn(after);
        }
        catch { return false; }
    }

    // From the Order 66 heading to the end of the file, which takes in the House rules. Each heading must be there exactly once.
    static string RulesIn(string text)
    {
        if (Regex.Matches(text, @"(?m)^## Order 66$").Count != 1 || Regex.Matches(text, @"(?m)^## House rules$").Count != 1) return null;
        int from = text.IndexOf("\n## Order 66\n", StringComparison.Ordinal);
        return from >= 0 && text.IndexOf("\n## House rules\n", StringComparison.Ordinal) > from ? text.Substring(from) : null;
    }

    // The user has said Icarus may change its own code, instructions and notes without asking.
    bool OwnFile(Ask a)
    {
        string full = Target(a);
        if (full == null) return false;
        string notes = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".claude\projects\C--Users-Alex\memory");
        string ext = Path.GetExtension(full).ToLowerInvariant();
        return (ext == ".cs" || ext == ".ps1") && full.StartsWith(Path.Combine(house, "src") + "\\", StringComparison.OrdinalIgnoreCase)
            || ext == ".md" && full.StartsWith(notes + "\\", StringComparison.OrdinalIgnoreCase)
            || Same(full, Path.Combine(house, "about-j.md"));
    }

    // And may build, check and switch on its own new version: exactly this command, with nothing added.
    bool OwnUpdate(Ask a)
    {
        if (a.Tool != "PowerShell" || Json.Get(a.Input, "dangerouslyDisableSandbox") as bool? == true) return false;
        string run = "powershell -NoProfile -ExecutionPolicy Bypass -File '" + Path.Combine(house, @"src\update.ps1") + "'", cmd = Json.Str(a.Input, "command").Trim();
        return cmd == run || cmd == run + " -CheckOnly";
    }

    // On 25 December 2026 the user said running tests and searching the web don't need asking about either.
    // Tests: one of Icarus's own test scripts on its own, with nothing but simple options after it.
    bool OwnTest(Ask a)
    {
        if (a.Tool != "PowerShell" || Json.Get(a.Input, "dangerouslyDisableSandbox") as bool? == true) return false;
        string start = "powershell -NoProfile -ExecutionPolicy Bypass -File '" + Path.Combine(house, @"src\tests") + "\\", cmd = Json.Str(a.Input, "command").Trim();
        return cmd.StartsWith(start, StringComparison.Ordinal) && Regex.IsMatch(cmd.Substring(start.Length), @"\A[\w-]+\.ps1'( -[A-Za-z]+( [\w,-]+)?)*\z");
    }

    static bool TheWeb(Ask a)
    {
        return a.Tool == "WebSearch" || a.Tool == "WebFetch" && Regex.IsMatch(Json.Str(a.Input, "url"), @"\Ahttps?://", RegexOptions.IgnoreCase);
    }

    // Peeking at files never needs asking. Pictures of the screen are different and still ask.
    static bool JustLooking(Ask a)
    {
        if (a.Tool == "Read") return Peek.Path(Json.Str(a.Input, "file_path"));
        if (a.Tool == "Glob") return Peek.Path(Json.Str(a.Input, "path")) && Peek.Path(Json.Str(a.Input, "pattern"));
        if (a.Tool == "Grep") return Peek.Path(Json.Str(a.Input, "path"));
        return a.Tool == "PowerShell" && Json.Get(a.Input, "dangerouslyDisableSandbox") as bool? != true && Peek.Only(Json.Str(a.Input, "command"));
    }
}

static class Peek
{
    static HashSet<string> Set(string s) { return new HashSet<string>(s.Split(new[] { ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase); }

    static readonly HashSet<string> Commands = Set(@"Get-ChildItem Get-Item Get-ItemProperty Get-Content Get-FileHash Get-Date Get-Process Get-Service Get-PSDrive Get-Volume Get-Location Get-Acl
        Test-Path Split-Path Join-Path Resolve-Path Select-Object Select-String Where-Object ForEach-Object Sort-Object Group-Object Measure-Object Compare-Object
        Format-List Format-Table Out-String Write-Output gci ls dir gc cat gi select where ? foreach % sort group measure fl ft echo");
    static readonly HashSet<string> Each = Set("ForEach-Object foreach %");
    static readonly HashSet<string> Nodes = Set(@"ScriptBlockAst NamedBlockAst StatementBlockAst PipelineAst CommandAst CommandParameterAst CommandExpressionAst StringConstantExpressionAst ExpandableStringExpressionAst
        ConstantExpressionAst VariableExpressionAst MemberExpressionAst InvokeMemberExpressionAst BinaryExpressionAst UnaryExpressionAst ParenExpressionAst SubExpressionAst ArrayExpressionAst ArrayLiteralAst
        HashtableAst IndexExpressionAst ScriptBlockExpressionAst AssignmentStatementAst IfStatementAst ForEachStatementAst TypeExpressionAst TypeConstraintAst ConvertExpressionAst ContinueStatementAst BreakStatementAst");
    static readonly HashSet<string> Types = Set("math string int long double bool datetime timespan array pscustomobject char System.Math System.String System.DateTime IO.Path System.IO.Path");
    static readonly HashSet<string> Methods = Set("ToString Substring Trim TrimStart TrimEnd StartsWith EndsWith Contains IndexOf ToLower ToUpper PadLeft PadRight AddDays AddHours AddMinutes GetValue");
    static readonly HashSet<string> StaticMethods = Set("Round Floor Ceiling Max Min Abs Join Format IsNullOrEmpty IsNullOrWhiteSpace Parse GetFileName GetExtension GetFileNameWithoutExtension GetDirectoryName Combine");

    public static bool Only(string command)
    {
        try
        {
            Token[] tokens; ParseError[] errors;
            ScriptBlockAst script = Parser.ParseInput(command, out tokens, out errors);
            if (errors.Length > 0 || script.ParamBlock != null || script.ScriptRequirements != null) return false;
            List<Ast> all = script.FindAll(delegate { return true; }, true).ToList();
            return all.Any(n => n is CommandAst || n is ExpressionAst) && all.All(Fine);
        }
        catch { return false; }
    }

    static bool Fine(Ast n)
    {
        if (!Nodes.Contains(n.GetType().Name)) return false; // functions, redirections, traps, using and the rest
        CommandAst c = n as CommandAst;
        if (c != null)
        {
            // Must be a plain name: no "&", no ".", no name worked out while running.
            if (c.InvocationOperator != TokenKind.Unknown || c.Redirections.Count > 0) return false;
            StringConstantExpressionAst name = c.CommandElements[0] as StringConstantExpressionAst;
            if (name == null || !Commands.Contains(name.Value)) return false;
            // "ForEach-Object Delete" would call Delete on every item, so only script blocks are allowed there.
            if (Each.Contains(name.Value) && !c.CommandElements.Skip(1).All(e => e is ScriptBlockExpressionAst)) return false;
            foreach (CommandParameterAst p in c.CommandElements.OfType<CommandParameterAst>())
                if ("ComputerName".StartsWith(p.ParameterName, StringComparison.OrdinalIgnoreCase) && p.ParameterName.Length > 1 || "CimSession".StartsWith(p.ParameterName, StringComparison.OrdinalIgnoreCase) && p.ParameterName.Length > 1) return false;
            return true;
        }
        if (n is CommandExpressionAst) return ((CommandExpressionAst)n).Redirections.Count == 0;
        AssignmentStatementAst set = n as AssignmentStatementAst;
        if (set != null) return Plain(set.Left); // only ordinary variables: "$file.Attributes = ..." changes a file
        UnaryExpressionAst u = n as UnaryExpressionAst;
        if (u != null) return !(u.TokenKind == TokenKind.PlusPlus || u.TokenKind == TokenKind.MinusMinus || u.TokenKind == TokenKind.PostfixPlusPlus || u.TokenKind == TokenKind.PostfixMinusMinus) || Plain(u.Child);
        VariableExpressionAst v = n as VariableExpressionAst;
        if (v != null) return !v.Splatted && (!v.VariablePath.IsDriveQualified || v.VariablePath.DriveName.Equals("env", StringComparison.OrdinalIgnoreCase));
        InvokeMemberExpressionAst call = n as InvokeMemberExpressionAst;
        if (call != null)
        {
            StringConstantExpressionAst m = call.Member as StringConstantExpressionAst;
            return m != null && (call.Static ? StaticMethods : Methods).Contains(m.Value);
        }
        if (n is TypeExpressionAst) return Types.Contains(((TypeExpressionAst)n).TypeName.FullName);
        if (n is TypeConstraintAst) return Types.Contains(((TypeConstraintAst)n).TypeName.FullName);
        StringConstantExpressionAst s = n as StringConstantExpressionAst;
        if (s != null) return !Remote(s.Value);
        ExpandableStringExpressionAst x = n as ExpandableStringExpressionAst;
        if (x != null) return !Remote(x.Value);
        return true;
    }

    // Opening a path on another computer sends it the user's sign-in details.
    static bool Remote(string s) { s = s.Trim().Replace('/', '\\'); return s.StartsWith(@"\\") || s.IndexOf(@"::\\", StringComparison.Ordinal) >= 0; }

    static bool Plain(ExpressionAst e) { VariableExpressionAst v = e as VariableExpressionAst; return v != null && !v.Splatted && !v.VariablePath.IsDriveQualified && v.VariablePath.IsUnqualified; }

    public static bool Path(string p) { return !Remote(p ?? ""); }
}

// "Execute order 66", typed or said by the user along with a command, means: do this one job without asking.
// It never covers passwords, purchases or personal information. Permanent deletion, sending or posting, and security
// settings still ask, unless the user's own message plainly called for them. These word lists can't catch everything,
// so about-j.md tells Icarus to keep to the same limits.
static class Order66
{
    const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    const string Name = @"order\s*(66|sixty[\s-]*six)\b";
    static readonly string[] Tools = { "PowerShell", "Bash", "Write", "Edit", "NotebookEdit", "WebSearch", "WebFetch", "Agent", "Task", "Skill" };

    const string Private = @"passw(or)?d|passphrase|credential|cmdkey|\bvault|Login Data|\bcookies?\b|SecureString|\.ssh\b|id_rsa|id_ed25519|\.aws\b|\.env\b|api[_-]?key|(access|auth|refresh)[_-]?token|\bwallet|(credit|debit|bank) ?card|ProtectedData|\b(checkout|purchase|buy)\b";
    const string Delete = @"\b(Remove|Uninstall)-\w+|\bClear-(Content|Item|ItemProperty|RecycleBin|Disk)\b|(?<![\w.-])(rm|ri|rd|rmdir|del|erase|clc)(?=\s)|\bDelete\w*\s*\(|::Delete|-Method\s+['""]?delete|\bFormat-Volume|\bformat(\.com)?\s+[a-z]:|\b(diskpart|cipher|sdelete|vssadmin)\b|/(mir|purge|move|mov)\b|\bgit\s+(clean|reset)\b|\buninstall\b";
    const string Send = @"\bSend-\w+|smtp|\.Send\w*\s*\(|-Method\s+['""]?(post|put|patch)|-(InFile|Form|Body)\b|\.?Upload\w*\s*\(|(Post|Put)Async|\bgit\s+push|\bcurl(\.exe)?\b.*\s(-d|-F|-T|-X|--data\S*|--form\S*|--upload\S*|--request|--json)\b|\b(scp|sftp|ftp|rclone)\b|\bgh\s+(pr|issue|release|gist|repo|api)\b|\bnpm\s+publish";
    const string Security = @"MpPreference|Defender|firewall|\bnetsh\b|Set-ExecutionPolicy|EnableLUA|\\Policies\\|Local(User|Group)|\bnet1?(\.exe)?\s+(user|localgroup|share)|\b(icacls|takeown|bcdedit|manage-bde|secedit|auditpol|certutil)\b|Set-Acl|SetAccessControl|BitLocker|-Certificate\b|\s-e(c|nc\w*)\s|(?<!\bwinget\b[^|;&\r\n]*)\s-e\s|Invoke-Expression|\biex\b|CurrentVersion\\Run|\\Startup\\|schtasks|ScheduledTask|\\\.claude\\settings";

    // Did the user give the order, rather than talk about it? Only the first and last lines count, in case of pasted text.
    public static bool Given(string message)
    {
        string[] lines = (message ?? "").Replace('\u2019', '\'').Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
        if (lines.Length == 0) return false;
        foreach (string line in new[] { lines[0], lines[lines.Length - 1] })
            foreach (string s in Regex.Split(line, @"[.!?]+"))
            {
                if (Regex.IsMatch(s, @"^\W*((and|now|so|ok|okay|please|do|use|go|icarus)\W+)*" + Name + @"\W*$", Loose)) return true;
                Match m = Regex.Match(s, @"\b(execute|initiate|commence|activate|enact|invoke)\b[\w ,']{0,12}\b" + Name, Loose);
                if (!m.Success || Regex.IsMatch(s, @"^\W*(what|how|why|does|did|is|are|should|will|was)\b|\b(say|says|said|mean|means|rule|called|whenever)\b", Loose)) continue;
                if (!Regex.IsMatch(s.Substring(0, m.Index), @"\b(\w+n't|dont|not|never|without|cancel|stop|no)\s+(\w+\s+){0,3}$", Loose)) return true;
            }
        return false;
    }

    // May this step go ahead without asking, given the message that carried the order?
    public static bool Covers(Ask a, string message)
    {
        if (!Tools.Contains(a.Tool) || Json.Get(a.Input, "dangerouslyDisableSandbox") as bool? == true) return false;
        // For file edits it's where the file is that matters, not every word inside it.
        string what = a.Tool == "Write" || a.Tool == "Edit" || a.Tool == "NotebookEdit" ? (a.Detail ?? "").Split('\n')[0] : a.Detail ?? "";
        if (Regex.IsMatch(what, Private, Loose)) return false;
        return Clear(what, Delete, message, @"delet\w*|remov\w*|eras\w*|wip(e|ing)|uninstall\w*|clear\w*")
            && Clear(what, Send, message, @"send\w*|post(ing)?|upload\w*|e-?mail\w*|publish\w*|push")
            && Clear(what, Security, message, @"security|firewall|defender|antivirus|permissions?|startup|start-up|schedul\w*");
    }

    static bool Clear(string what, string risk, string message, string words)
    {
        if (!Regex.IsMatch(what, risk, Loose)) return true;
        // The user must have asked for it, and not have said "don't" about it anywhere.
        string[] parts = Regex.Split((message ?? "").Replace('\u2019', '\''), @"[.!?;,\n]+|\bbut\b", Loose).Where(p => Regex.IsMatch(p, @"\b(" + words + @")\b", Loose)).ToArray();
        return parts.Length > 0 && !parts.Any(p => Regex.IsMatch(p, @"\b(\w+n't|dont|not|never|without|no|except)\b", Loose));
    }
}
