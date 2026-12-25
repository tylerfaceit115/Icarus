// J.exe - J's room: a chat window around the Claude engine that ships with the VS Code extension.
// Compiled with the C# 5 compiler that ships with Windows; see build.ps1.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Dict = System.Collections.Generic.Dictionary<string, object>;
using Path = System.IO.Path;

static class Program
{
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);

    // A few lines about each swap to a new version, in case one ever goes wrong.
    public static void Trace(string what)
    {
        try { string f = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "swap-log.txt"); if (File.Exists(f) && new FileInfo(f).Length > 50000) File.Delete(f); File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + Process.GetCurrentProcess().Id + "  " + what + "\r\n"); } catch { }
    }
    static EventWaitHandle Signal(string name) { return new EventWaitHandle(false, EventResetMode.ManualReset, name); }

    [STAThread]
    static void Main(string[] args)
    {
        // Opened by the version before, to take over from it.
        HouseWindow next = null; string from = args.Length > 1 && args[0] == "--after" ? args[1] : null;
        if (from != null)
        {
            Talk.Load(AppDomain.CurrentDomain.BaseDirectory); MakeApp(); next = new HouseWindow(); next.TakeOver(args);
            next.Loaded += delegate { using (EventWaitHandle on = Signal("J-on-" + from)) on.Set(); Trace("on screen"); };
            using (EventWaitHandle up = Signal(HouseWindow.UpName(from))) up.Set(); // it works, so the old one can go
            Trace("ready to take over from " + from);
        }
        HouseWindow mine; string me = Process.GetCurrentProcess().Id.ToString(); bool taken = false;
        // One Icarus per folder, so a test copy never gets in the way of the real one.
        using (EventWaitHandle nextIsOn = Signal("J-on-" + me))
        {
            using (Mutex m = new Mutex(false, "J-house-" + AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\').ToLowerInvariant().Replace('\\', '_')))
            {
                try { taken = m.WaitOne(from != null ? 30000 : 0); } catch (AbandonedMutexException) { taken = true; }
                if (!taken)
                {
                    if (from != null) { Trace("the old one never left, so I did"); return; }
                    foreach (Process p in Process.GetProcessesByName("J"))
                        if (p.MainWindowHandle != IntPtr.Zero) { ShowWindow(p.MainWindowHandle, 9); SetForegroundWindow(p.MainWindowHandle); }
                    return;
                }
                if (next == null) { Talk.Load(AppDomain.CurrentDomain.BaseDirectory); MakeApp(); next = new HouseWindow(); }
                mine = next; Application.Current.Run(mine); m.ReleaseMutex();
            }
            if (!mine.HandedOver) return;
            // Don't leave the user with nothing: see the new one on screen first, and if it isn't, open it afresh.
            bool on = nextIsOn.WaitOne(20000); Trace(on ? "handed over" : "the new one didn't appear, so I'm opening it again");
            if (!on) try { Process.Start(HouseWindow.Exe); } catch (Exception x) { Trace(x.Message); }
        }
    }
    static void MakeApp()
    {
            Application app = new Application();
            app.DispatcherUnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs e)
            {
                MessageBox.Show("Something went wrong in my window:\n\n" + e.Exception.Message, "Icarus");
                e.Handled = true;
            };
    }
}

static class Json
{
    static JavaScriptSerializer Make() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 500 }; }
    public static string Write(object o) { return Make().Serialize(o); }
    public static Dict Read(string s) { try { return Make().DeserializeObject(s) as Dict; } catch { return null; } }
    public static object Get(Dict d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? v : null; }
    public static string Str(Dict d, string k) { return Get(d, k) as string ?? ""; }
    public static Dict Obj(Dict d, string k) { return Get(d, k) as Dict; }
}

// The Claude engine, run as a child process that exchanges one JSON object per line.
class Engine
{
    Process proc;
    StreamWriter input;
    readonly StringBuilder errors = new StringBuilder();
    public Action<Dict> OnMessage;
    public Action<string> OnExit;

    public static string Find()
    {
        List<FileInfo> found = new List<FileInfo>();
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string ext = Path.Combine(home, @".vscode\extensions");
        if (Directory.Exists(ext))
            foreach (string d in Directory.GetDirectories(ext, "anthropic.claude-code-*"))
            {
                FileInfo f = new FileInfo(Path.Combine(d, @"resources\native-binary\claude.exe"));
                if (f.Exists) found.Add(f);
            }
        if (found.Count > 0) return found.OrderByDescending(f => f.LastWriteTimeUtc).First().FullName;
        string local = Path.Combine(home, @".local\bin\claude.exe");
        return File.Exists(local) ? local : null;
    }

    public void Start(string exe, string prompt, string resume, string extra)
    {
        string args = "-p --input-format stream-json --output-format stream-json --verbose --include-partial-messages"
            + " --permission-mode default --permission-prompt-tool stdio"
            + " --disallowedTools AskUserQuestion EnterPlanMode EnterWorktree"
            + " --append-system-prompt-file \"" + prompt + "\"" + extra;
        if (resume != null) args += " --resume " + resume;
        ProcessStartInfo si = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        // If J was opened from inside another Claude session, don't inherit that session's identity.
        foreach (string k in si.EnvironmentVariables.Keys.Cast<string>().ToArray())
            if (k.StartsWith("claudecode", StringComparison.OrdinalIgnoreCase) || k.StartsWith("claude_code_", StringComparison.OrdinalIgnoreCase))
                si.EnvironmentVariables.Remove(k);
        Process p = new Process { StartInfo = si, EnableRaisingEvents = true };
        proc = p;
        p.Start();
        input = new StreamWriter(p.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
        p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) lock (errors) errors.AppendLine(e.Data); };
        p.BeginErrorReadLine();
        Thread t = new Thread(delegate()
        {
            string line;
            try
            {
                while ((line = p.StandardOutput.ReadLine()) != null)
                {
                    Dict d = Json.Read(line);
                    if (d != null && OnMessage != null) OnMessage(d);
                }
                p.WaitForExit();
            }
            catch { }
            string err; lock (errors) err = errors.ToString().Trim();
            if (OnExit != null) OnExit(err);
        });
        t.IsBackground = true;
        t.Start();
    }

    public void Send(object o) { input.WriteLine(Json.Write(o)); }

    public void Stop()
    {
        OnMessage = null; OnExit = null;
        try { input.Close(); } catch { }
        try { if (!proc.WaitForExit(1500)) proc.Kill(); } catch { }
    }
}

class Ask
{
    public string Id, Tool, Title, Detail, Scope, ScopeLabel;
    public Dict Input;
}

partial class HouseWindow : Window
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
    [DllImport("user32.dll")] static extern bool FlashWindow(IntPtr h, bool invert);

    readonly string house = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
    readonly string sessionFile;
    readonly Room room = new Room();
    TextBox box; Button send; TextBlock status;
    Border askCard; TextBlock askTitle; TextBox askDetail; Button askScope;
    readonly Queue<Ask> asks = new Queue<Ask>();
    readonly HashSet<string> trusted = new HashSet<string>();
    Engine engine; Bubble live; string liveText = "";
    bool busy, stopping, resumed, sawInit; string lastSent; int counter;

    public HouseWindow()
    {
        sessionFile = Path.Combine(house, "last-chat.txt");
        Title = "Icarus"; Width = 720; Height = 920; MinWidth = 420; MinHeight = 520;
        Background = Paper; Foreground = Ink; FontFamily = new FontFamily("Segoe UI"); FontSize = 14;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Rect wa = SystemParameters.WorkArea;
        Height = Math.Min(Height, wa.Height - 20);
        Left = wa.Right - Width - 16; Top = wa.Bottom - Height - 10;
        Build();
        SourceInitialized += delegate
        {
            IntPtr h = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(h).AddHook(Hook);
            if (!RegisterHotKey(h, 1, 0x4003, 0x4A)) Note("Ctrl+Alt+J is taken by another program, so that shortcut won't call me.");
        };
        Loaded += delegate { box.Focus(); StartEngine(true); };
        Closing += delegate
        {
            if (engine != null) engine.Stop();
            // Screenshots are only for the current session.
            if (!swapping) try { Directory.Delete(Path.Combine(Path.GetTempPath(), "J"), true); } catch { }
        };
    }

    IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == 0x0312)
        {
            if (WindowState != WindowState.Minimized && IsActive) WindowState = WindowState.Minimized;
            else { WindowState = WindowState.Normal; Activate(); box.Focus(); }
            handled = true;
        }
        return IntPtr.Zero;
    }

    // ---- voice and ears ----

    Button stop, voiceButton; Mouth mouth; bool speak;
    string VoiceOffFile { get { return Path.Combine(house, "voice-off.txt"); } }
    string VoiceFile { get { return Path.Combine(house, "voice.txt"); } }

    void StartMouth()
    {
        if (!Talk.Ready) { Note("I can't find my speech files in " + Path.Combine(house, "talk") + ", so I can't talk or listen."); return; }
        int v = 0; try { if (File.Exists(VoiceFile)) int.TryParse(File.ReadAllText(VoiceFile).Trim(), out v); } catch { }
        mouth = new Mouth(v);
        mouth.OnTrouble = delegate(string t) { Dispatcher.BeginInvoke(new Action(delegate { Note(t); })); };
        mouth.Start();
    }

    void NextVoice()
    {
        if (mouth == null) return;
        mouth.Hush(); mouth.Voice = (mouth.Voice + 1) % Mouth.Voices.Length;
        try { File.WriteAllText(VoiceFile, mouth.Voice.ToString()); } catch { }
        string name = Mouth.Names[mouth.Voice];
        Small("Voice: " + name); Say("How's this? This voice is called " + name + ". Say change voice to hear another.");
    }

    // What to read aloud: no code blocks, web addresses, long file paths, Markdown marks or emoji.
    static string Spoken(string md)
    {
        string t = Regex.Replace(Unmark(md), @"```[\s\S]*?(```|$)", " ");
        t = Regex.Replace(t, @"\[([^\]]+)\]\([^)]*\)", "$1");
        t = Regex.Replace(t, @"https?://\S+", "a web link");
        t = Regex.Replace(t, @"`[A-Za-z]:\\(?:[^`\\]*\\)*([^`\\]*)`", "$1");
        return Regex.Replace(t, @"[*`#]|\p{Cs}|\p{So}|\uFE0F", "").Trim();
    }

    void Say(string md)
    {
        if (!speak || mouth == null || holding != null || scheduledRun) return; // never start talking while the user is mid-thought
        string t = Spoken(md);
        if (t.Length > 0) mouth.Say(t);
    }

    void Hush() { toSay = ""; if (mouth != null) mouth.Hush(); }

    // Speaks a reply sentence by sentence while it is still being written.
    string toSay = ""; bool inCode, streamed;
    void SayAsWritten(string more, bool end)
    {
        toSay += more;
        while (true)
        {
            int code = toSay.IndexOf("```");
            if (inCode)
            {
                if (code < 0) { if (toSay.Length > 3) toSay = toSay.Substring(toSay.Length - 3); break; }
                toSay = toSay.Substring(code + 3); inCode = false; continue;
            }
            Match m = Regex.Match(code < 0 ? toSay : toSay.Substring(0, code), @"^[\s\S]{12,}?(?:[.!?:][""')\]*]*(?=\s)|\n)");
            if (m.Success) { Say(m.Value); toSay = toSay.Substring(m.Length); continue; }
            if (code < 0) break;
            Say(toSay.Substring(0, code)); toSay = toSay.Substring(code + 3); inCode = true;
        }
        if (end) { if (!inCode) Say(toSay); toSay = ""; inCode = false; }
    }

    void ShowVoice()
    {
        voiceButton.Content = speak ? "\uE767" : "\uE74F"; voiceButton.Foreground = speak ? Green : Faint;
        voiceButton.ToolTip = speak ? "My voice is on. Click to mute me." : "My voice is off. Click to hear me.";
        AutomationProperties.SetName(voiceButton, (string)voiceButton.ToolTip);
    }

    void ToggleVoice()
    {
        speak = !speak; ShowVoice();
        if (!speak) Hush();
        try { if (speak) File.Delete(VoiceOffFile); else File.WriteAllText(VoiceOffFile, "off"); } catch { }
    }

    Button earsButton; Ears ears; DispatcherTimer talkTimer;
    bool talking, byVoice, called, usedTools, onSpeakers; int echoes; DateTime followUntil = DateTime.MinValue, holdUntil;
    string holding; // what the user is part-way through saying
    readonly HashSet<string> waiting = new HashSet<string>(); // messages sent mid-job that Icarus hasn't started reading yet
    string EarsOffFile { get { return Path.Combine(house, "ears-off.txt"); } }

    void StartEars()
    {
        if (ears != null || !Talk.Ready) return;
        Ears e = new Ears();
        e.OnText = delegate(string t, DateTime from, DateTime to) { Dispatcher.BeginInvoke(new Action(delegate { if (ears == e) Heard(t, from, to); })); };
        e.OnHearing = delegate(bool on) { Dispatcher.BeginInvoke(new Action(delegate { if (ears == e) ShowEars(on); })); };
        e.OnTrouble = delegate(string t) { Dispatcher.BeginInvoke(new Action(delegate { if (ears == e) Note(t); })); };
        try { e.Start(); ears = e; }
        catch (Exception x) { e.Stop(); Note("I couldn't turn my ears on: " + x.Message); }
        ShowEars(false);
    }

    void StopEars() { if (ears != null) { ears.Stop(); ears = null; } followUntil = DateTime.MinValue; ShowEars(false); }

    void ToggleEars()
    {
        if (ears != null) { StopEars(); try { File.WriteAllText(EarsOffFile, "off"); } catch { } }
        else { try { File.Delete(EarsOffFile); } catch { } StartEars(); }
        if (!busy) SetBusy(false);
    }

    // Green: listening. Red: hearing something right now. Pale with a line through it: ears off.
    void ShowEars(bool hearing)
    {
        earsButton.Content = ears != null ? "\uE720" : "\uEC54";
        earsButton.Background = ears == null ? Mono : hearing ? Hot : Fill;
        earsButton.Foreground = ears == null ? Faint : Brushes.White;
        earsButton.ToolTip = ears != null ? "My ears are on. Click to turn them off." : "My ears are off. Click to turn them on.";
        AutomationProperties.SetName(earsButton, (string)earsButton.ToolTip);
    }

    string ReadyText() { return ears != null ? "Listening for \u201CIcarus\u201D" : "Ready"; }

    // Speech counts if it starts with Icarus's name or is part of a spoken conversation already under way.
    void Heard(string text, DateTime from, DateTime to)
    {
        if (Ears.Filler(text)) return;
        if (mouth != null && mouth.IsEcho(text)) { if (++echoes >= 2) onSpeakers = true; return; }
        string said = Ears.ForJ(text);
        if (said == null)
        {
            if (!(from <= followUntil || holding != null || byVoice && talking)) return;
            if (talking && Ears.Nod(text)) return;
            said = text;
        }
        byVoice = true;
        bool wasTalking = talking;
        Hush();
        if (said.Length == 0) { called = true; followUntil = DateTime.UtcNow.AddSeconds(12); status.Text = "I'm listening..."; Say("Yes?"); return; }
        if (Ears.IsStop(said))
        {
            // While talking, "stop" means stop talking; it only ends a job if Icarus is quietly working on one.
            holding = null; followUntil = DateTime.UtcNow.AddSeconds(12);
            if (!wasTalking || !usedTools) StopTurn();
            return;
        }
        if (Regex.IsMatch(said, @"^\W*(can you |could you |please )*(change|switch|next|different|another|try a different|try another)( your| the| a| to| another| different)* voices?\b[^a-z]*$", RegexOptions.IgnoreCase)) { NextVoice(); return; }
        holding = holding == null ? said : holding + " " + said;
        holdUntil = DateTime.UtcNow.AddMilliseconds(Ears.Unfinished(said) ? 1300 : 100);
        status.Text = "I'm listening...";
    }

    void SendSpoken()
    {
        string t = holding; holding = null;
        followUntil = DateTime.UtcNow.AddSeconds(4); // in case that was only a pause for breath
        SendText(t, TagFor(t, true));
    }

    // For a few seconds after a spoken exchange, Icarus's name isn't needed.
    void OpenFollowUp()
    {
        if (byVoice && !talking && (!busy || called)) followUntil = DateTime.UtcNow.AddSeconds(12);
        called = false;
    }

    void WatchTalking()
    {
        bool hearing = ears != null && ears.Busy, now = mouth != null && mouth.Talking;
        if (now) talking = true;
        else if (talking) { talking = false; OpenFollowUp(); }
        // Pause the moment someone speaks, and carry on if it turns out not to be meant for Icarus.
        // On loudspeakers the voice Icarus hears may be its own, so there it waits for the words instead.
        if (mouth != null) mouth.Paused = now && hearing && !onSpeakers;
        if (holding != null && DateTime.UtcNow >= holdUntil && (!hearing || DateTime.UtcNow >= holdUntil.AddSeconds(8))) SendSpoken();
        stop.Visibility = busy || talking ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- engine ----

    void StartEngine(bool tryResume)
    {
        SetBusy(false);
        string exe = Engine.Find();
        if (exe == null)
        {
            Note("I can't find the Claude engine. I use the one inside the Claude Code extension for VS Code, so please check that it's still installed, then open me again.");
            send.IsEnabled = false; status.Text = "Not connected"; return;
        }
        string id = null;
        if (tryResume && File.Exists(sessionFile))
        {
            string s = File.ReadAllText(sessionFile).Trim();
            Guid g; if (Guid.TryParse(s, out g)) id = g.ToString();
        }
        if (id != null) project = Json.Str(ReadStore(ChatProjectsFile), id);
        ShowChoices(); resumed = id != null; sawInit = false; background.Clear();
        Engine e = new Engine();
        e.OnMessage = delegate(Dict d) { Dispatcher.BeginInvoke(new Action(delegate { if (engine == e) Handle(d); })); };
        e.OnExit = delegate(string err) { Dispatcher.BeginInvoke(new Action(delegate { if (engine == e) Exited(err); })); };
        engine = e;
        try { e.Start(exe, PromptFile(), id, ExtraArgs(id != null)); }
        catch (Exception x) { engine = null; Note("I couldn't start: " + x.Message); return; }
        if (ChatEmpty) Welcome(resumed); updated = false;
    }

    void Exited(string err)
    {
        engine = null; asks.Clear(); waiting.Clear(); ShowAsk();
        if (resumed && !sawInit)
        {
            // The saved chat could not be reopened: start a new one and deliver what the user just said.
            try { File.Delete(sessionFile); } catch { }
            string again = busy ? lastSent : null;
            Note("I couldn't reopen our last chat, so this is a new one.");
            StartEngine(false);
            if (again != null) { carry = lastFiles; Deliver(again); }
            return;
        }
        SetBusy(false);
        Note("My engine stopped. Send a message and I'll restart." + (err.Length > 0 ? "\n" + err : ""));
    }

    void SendBox()
    {
        string text = box.Text.Trim();
        if (text.Length == 0 && attached.Count == 0) return;
        if (text.Length == 0) text = "Have a look at this.";
        byVoice = false; followUntil = DateTime.MinValue;
        if (editing != null) { Border from = editing; if (!GoBack(from)) return; EndEdit(); }
        if (SendText(text, TagFor(text, false))) box.Clear();
    }

    // The message that gave Order 66, while that job is running. It can be typed or said: the user chose that.
    string order; const string OrderTag = "[order 66] ";
    static string TagFor(string text, bool spoken) { return (Order66.Given(text) ? OrderTag : "") + (spoken ? "[spoken] " : ""); }

    bool SendText(string text, string tag = "")
    {
        if (engine == null) StartEngine(true);
        if (engine == null) return false;
        ShowTab(false); ShowUser(text); scheduledRun = false; lastTouched = DateTime.UtcNow;
        if (attached.Count > 0) { carry = new List<string>(attached); attached.Clear(); FillTray(); ShowFiles(carry); }
        Deliver(tag + text);
        return true;
    }

    void Deliver(string text)
    {
        Hush();
        lastSent = text; lastFiles = carry; carry = null;
        Dict message = new Dict { { "type", "user" }, { "message", new Dict { { "role", "user" }, { "content", WithFiles(text, lastFiles) } } } };
        if (busy)
        {
            // Mid-job, "now" gets it read within about a second: a running command carries on in the background,
            // and a reply being written stops there. Without it, the message waits for the command to finish.
            string id = Guid.NewGuid().ToString(); waiting.Add(id);
            message["uuid"] = id; message["priority"] = "now"; message["origin"] = new Dict { { "kind", "human" } };
            status.Text = "Got your message...";
        }
        else { stopping = false; usedTools = false; SetBusy(true); }
        if (text.StartsWith(OrderTag)) { order = text.Substring(OrderTag.Length); Small("Order 66 is on for this job"); }
        else if (order != null && text.StartsWith("[spoken] ")) { order = null; Small("Order 66 is off, because I heard something new"); }
        Try(message);
    }

    // The engine says when it has started reading a message that was sent mid-job.
    void Progress(string id, string state)
    {
        if (state == "queued" || !waiting.Remove(id)) return;
        if (state == "started")
        {
            usedTools = false; // so the first thing said about the new message is shown and spoken
            stopping = false; SetBusy(true);
        }
        else if (waiting.Count == 0 && turnOver) SetBusy(false); // it was cancelled, and nothing else is running
    }
    bool turnOver;

    void Try(object o)
    {
        try { if (engine != null) engine.Send(o); }
        catch (Exception x) { waiting.Clear(); Note("I couldn't reach my engine: " + x.Message); SetBusy(false); }
    }

    void StopTurn()
    {
        if (!busy) return;
        Hush(); stopping = true; order = null; status.Text = "Stopping...";
        while (asks.Count > 0) Reply(asks.Dequeue(), false);
        ShowAsk();
        Try(new Dict { { "type", "control_request" }, { "request_id", "j" + (++counter) }, { "request", new Dict { { "subtype", "interrupt" }, { "cancel_queued", true } } } });
    }

    void SetBusy(bool on)
    {
        if (on && !busy) { busySince = DateTime.UtcNow; lastAnswer = ""; made.Clear(); reported = -1; steps = 0; }
        busy = on;
        stop.Visibility = on || talking ? Visibility.Visible : Visibility.Collapsed;
        if (asks.Count == 0) Mood(on ? "Thinking..." : ReadyText(), on ? "think" : "idle");
        if (!on) { order = null; OpenFollowUp(); } Meter();
    }

    void Mood(string text, string mood)
    {
        status.Text = text; room.SetMood(mood);
        Dot.Color = (Color)ColorConverter.ConvertFromString(mood == "ask" ? "#FF8D73" : mood == "idle" ? "#5BC79A" : "#F0C04E");
    }

    void Handle(Dict d)
    {
        string type = Json.Str(d, "type");
        if (type == "system" && Json.Str(d, "subtype") == "init")
        {
            sawInit = true;
            try { File.WriteAllText(sessionFile, Json.Str(d, "session_id")); } catch { }
            RememberProject(Json.Str(d, "session_id"));
        }
        else if (type == "system") StillRunning(d);
        else if (type == "command_lifecycle") Progress(Json.Str(d, "command_uuid"), Json.Str(d, "state"));
        else if (type == "control_response") UsageAnswer(d);
        else if (type == "control_request") Request(d);
        else if (type == "control_cancel_request")
        {
            string id = Json.Str(d, "request_id");
            Ask[] keep = asks.Where(a => a.Id != id).ToArray();
            asks.Clear(); foreach (Ask a in keep) asks.Enqueue(a);
            ShowAsk();
        }
        else if (type == "result")
        {
            bool cutShort = Json.Str(d, "terminal_reason").StartsWith("aborted");
            SettleHeld(!stopping && !cutShort);
            live = null; liveText = ""; turnOver = true;
            if (waiting.Count > 0 && !stopping) return; // only making way for a new message: still at work
            if (stopping) Note("Stopped.");
            else if (Json.Get(d, "is_error") as bool? == true)
            {
                string r = Json.Str(d, "result");
                Note("That didn't work: " + (r.Length > 0 ? r : Json.Str(d, "subtype")));
            }
            bool worked = !stopping && Json.Get(d, "is_error") as bool? != true;
            stopping = false; SetBusy(false); JobDone(worked);
            if (!IsActive) FlashWindow(new WindowInteropHelper(this).Handle, true);
        }
        else if (Json.Str(d, "parent_tool_use_id").Length > 0) return; // a helper agent's own chatter
        else if (type == "stream_event")
        {
            Dict ev = Json.Obj(d, "event");
            if (Json.Str(ev, "type") == "message_start") { turnOver = false; if (!busy) SetBusy(true); toSay = ""; inCode = false; streamed = false; lastNote = null; }
            Dict delta = Json.Obj(ev, "delta");
            string why = Json.Str(delta, "stop_reason");
            if (why.Length > 0) SettleHeld(why != "tool_use");
            if (Json.Str(delta, "type") == "text_delta" && !usedTools)
            {
                Stream(Json.Str(delta, "text"));
                streamed = true; if (!stopping && waiting.Count == 0) SayAsWritten(Json.Str(delta, "text"), false);
            }
        }
        else if (type == "assistant")
        {
            object[] content = Json.Get(Json.Obj(d, "message"), "content") as object[];
            if (content == null) return;
            foreach (Dict c in content.OfType<Dict>())
            {
                if (Json.Str(c, "type") == "text")
                {
                    DropLive(); string words = TakeProgress(Json.Str(c, "text"));
                    if (words.Length == 0) { replacing = false; streamed = false; continue; } // only a progress mark
                    if (usedTools && !streamed) { held = held == null ? words : held + "\n\n" + words; continue; }
                    Render(words);
                    if (!stopping && waiting.Count == 0) { if (streamed) SayAsWritten("", true); else Say(words); }
                    streamed = false;
                }
                else if (Json.Str(c, "type") == "tool_use")
                {
                    usedTools = true; SettleHeld(false); steps++; Meter();
                    if (Json.Str(c, "name") == "Write" || Json.Str(c, "name") == "Edit") made.Add(Json.Str(Json.Obj(c, "input"), "file_path"));
                    Ask step = Describe(Json.Str(c, "name"), Json.Obj(c, "input"));
                    Log(step.Title, step.Detail); if (asks.Count == 0) Mood(step.Title + "...", "work");
                }
            }
        }
    }

    // ---- permission ----

    // Exactly one jhands command with no shell operators, so a trusted scope can't smuggle in anything else.
    Match HandsCommand(string cmd)
    {
        string exe = Regex.Escape(Path.Combine(house, "jhands.exe"));
        return Regex.Match(cmd, "^\\s*&\\s*[\"']" + exe + "[\"']\\s+(?<verb>[a-z]+)(?<rest>[^;|&\\r\\n$`(){}<>@#]*)$", RegexOptions.IgnoreCase);
    }

    Ask Describe(string tool, Dict input)
    {
        Ask a = new Ask { Tool = tool, Input = input ?? new Dict() };
        string file = Json.Str(a.Input, "file_path");
        if (tool == "PowerShell" || tool == "Bash")
        {
            string cmd = Json.Str(a.Input, "command"), about = Json.Str(a.Input, "description");
            a.Detail = cmd; a.Title = about.Length > 0 ? about : "Run a command";
            Match m = tool == "PowerShell" ? HandsCommand(cmd) : Match.Empty;
            if (m.Success)
            {
                string verb = m.Groups["verb"].Value.ToLowerInvariant();
                switch (verb)
                {
                    case "look": case "zoom": case "windows":
                        a.Title = verb == "windows" ? "See which windows are open" : "Look at your screen"; a.Scope = "eyes"; a.ScopeLabel = "Allow looking for this chat"; break;
                    case "tuck": a.Title = "Minimise my window"; a.Scope = "eyes"; a.ScopeLabel = "Allow looking for this chat"; break;
                    default:
                        a.Title = verb == "type" ? "Type on your keyboard" : verb == "key" ? "Press keys" : verb == "focus" ? "Switch windows" : "Use your mouse (" + verb + ")";
                        a.Scope = "hands"; a.ScopeLabel = "Allow mouse and keyboard for this chat"; break;
                }
            }
        }
        else if (tool == "Write" || tool == "Edit" || tool == "NotebookEdit")
        {
            if (file.Length == 0) file = Json.Str(a.Input, "notebook_path");
            a.Title = (tool == "Write" ? "Write " : "Edit ") + Path.GetFileName(file);
            a.Detail = file + "\n\n" + (tool == "Write" ? Json.Str(a.Input, "content")
                : tool == "Edit" ? "REPLACE:\n" + Json.Str(a.Input, "old_string") + "\n\nWITH:\n" + Json.Str(a.Input, "new_string") : Json.Str(a.Input, "new_source"));
            if (!Sensitive(file)) { a.Scope = "files"; a.ScopeLabel = "Allow file edits for this chat"; }
        }
        else if (tool == "Read") { a.Title = "Read " + Path.GetFileName(file); a.Detail = file; }
        else if (tool == "Glob" || tool == "Grep") { a.Title = "Search your files"; a.Detail = Json.Str(a.Input, "pattern") + "\n" + Json.Str(a.Input, "path"); }
        else if (tool == "WebSearch") { a.Title = "Search the web"; a.Detail = Json.Str(a.Input, "query"); }
        else if (tool == "TaskStop") { a.Title = "Stop what was running"; a.Detail = Json.Str(a.Input, "task_id"); }
        else if (tool == "WebFetch") { a.Title = "Open a web page"; a.Detail = Json.Str(a.Input, "url"); }
        else { a.Title = "Use " + tool.Replace("mcp__", "").Replace("__", ": ").Replace('_', ' '); a.Detail = Json.Write(a.Input); }
        return a;
    }

    // What may go ahead without asking is decided in Peek.cs, which can't itself be changed without asking.
    void Request(Dict d)
    {
        Dict r = Json.Obj(d, "request");
        string id = Json.Str(d, "request_id");
        if (Json.Str(r, "subtype") != "can_use_tool")
        {
            Try(new Dict { { "type", "control_response" }, { "response", new Dict { { "subtype", "error" }, { "request_id", id }, { "error", "Not supported by J" } } } });
            return;
        }
        Ask a = Describe(Json.Str(r, "tool_name"), Json.Obj(r, "input"));
        a.Id = id;
        if (stopping) { Reply(a, false); return; }
        if (NoNeedToAsk(a)) { Reply(a, true); return; }
        asks.Enqueue(a); ShowAsk();
        if (lastNote != null) { Render(lastNote); lastNote = null; }
        if (asks.Count == 1) Say(AskLine()); // approval itself is always a click, never a voice
        Tell("I need your okay", a.Title);
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (!IsActive) FlashWindow(new WindowInteropHelper(this).Handle, true);
    }

    // Said when permission is needed. Goes through them all in a mixed order before using any again.
    static readonly string[] AskLines =
    {
        "I need your okay on something.", "Quick one for you. Can I go ahead with this?", "Mind having a look at this one?", "This one needs a click from you.",
        "Your call on this one.", "Can I get a yes or no from you?", "I've hit a bit that needs your say-so.", "Before I do this, are you happy with it?",
        "Got a second? I need a decision from you.", "I'm at the door. Can you let me through?", "Permission to proceed, captain?", "Bentley says yes, but I should probably check with you.",
        "Just checking before I touch anything.", "Need a thumbs up from you here."
    };
    static readonly Random dice = new Random(); readonly List<string> askLeft = new List<string>(); string askedLast;
    string AskLine()
    {
        if (askLeft.Count == 0) askLeft.AddRange(AskLines.Where(l => l != askedLast));
        int i = dice.Next(askLeft.Count); askedLast = askLeft[i]; askLeft.RemoveAt(i); return askedLast;
    }

    void ShowAsk()
    {
        if (asks.Count == 0)
        {
            if (askCard.Visibility == Visibility.Visible) { askCard.Visibility = Visibility.Collapsed; if (busy) Mood("Working...", "work"); }
            return;
        }
        Ask a = asks.Peek();
        FillAsk(a);
        askCard.Visibility = Visibility.Visible;
        Mood("Waiting for your OK", "ask");
    }

    void Answer(bool ok, bool always)
    {
        if (asks.Count == 0) return;
        Ask a = asks.Dequeue();
        if (ok && always && a.Scope != null) trusted.Add(a.Scope);
        Reply(a, ok);
        // Anything already waiting under the same permission goes through too.
        while (asks.Count > 0 && asks.Peek().Scope != null && trusted.Contains(asks.Peek().Scope)) Reply(asks.Dequeue(), true);
        ShowAsk();
    }

    void Reply(Ask a, bool ok)
    {
        Dict answer = ok ? new Dict { { "behavior", "allow" }, { "updatedInput", a.Input } }
                         : new Dict { { "behavior", "deny" }, { "message", "The user said no to this action." } };
        Try(new Dict { { "type", "control_response" }, { "response", new Dict { { "subtype", "success" }, { "request_id", a.Id }, { "response", answer } } } });
        if (!ok && !stopping) Log("You said no to: " + a.Title, null);
    }

}

// The room itself: the window follows the real time of day, the lamp brightens while J works.
class Room : Canvas
{
    readonly Canvas me = new Canvas();
    readonly Ellipse glow, sun; readonly Rectangle sky; readonly Rectangle[] eyes = new Rectangle[2];
    readonly List<Ellipse> stars = new List<Ellipse>();
    readonly TextBlock bubble; readonly Rectangle screen;
    readonly TranslateTransform bob = new TranslateTransform();

    static Brush B(string h) { return (Brush)new BrushConverter().ConvertFromString(h); }

    T Put<T>(Canvas on, T s, double x, double y, double w, double h) where T : FrameworkElement
    {
        s.Width = w; s.Height = h; SetLeft(s, x); SetTop(s, y); on.Children.Add(s); return s;
    }
    Rectangle Box(Canvas on, string c, double x, double y, double w, double h, double r)
    {
        return Put(on, new Rectangle { Fill = B(c), RadiusX = r, RadiusY = r }, x, y, w, h);
    }

    public Room()
    {
        Width = 500; Height = 150; // The wall and floor run far past the room, so a stretched window shows more of them. The window trims the edges.
        Box(this, "#2F5D4C", -4000, -200, 8500, 330, 0);
        Box(this, "#9A6240", -4000, 124, 8500, 200, 0);
        Box(this, "#7D4D31", -4000, 124, 8500, 3, 0);

        Box(this, "#E9E2D0", 44, 20, 112, 78, 3);
        sky = Box(this, "#8CC7E8", 49, 25, 102, 68, 0);
        int[] sx = { 60, 78, 92, 118, 138, 70, 132 }, sy = { 36, 58, 34, 74, 40, 80, 62 };
        for (int i = 0; i < sx.Length; i++) stars.Add(Put(this, new Ellipse { Fill = Brushes.White }, sx[i], sy[i], 2.5, 2.5));
        sun = Put(this, new Ellipse(), 112, 34, 20, 20);
        Box(this, "#E9E2D0", 98, 25, 4, 68, 0); Box(this, "#E9E2D0", 49, 57, 102, 4, 0);
        Box(this, "#D8CFB8", 38, 97, 124, 6, 2);

        Lights(); Cat(); Poster();
        Put(this, new Ellipse { Fill = B("#3E6E8E") }, 196, 130, 190, 18); Put(this, new Ellipse { Fill = B("#E9E2D0") }, 206, 132, 170, 14); Put(this, new Ellipse { Fill = B("#B5473A") }, 214, 133.5, 154, 11);

        Box(this, "#7D4D31", 372, 54, 96, 5, 1);
        string[] book = { "#D9482B", "#E8B84A", "#8CC7E8", "#E9E2D0", "#D9482B", "#5B8F7B" }; int[] tall = { 28, 24, 30, 22, 26, 29 };
        for (int i = 0; i < book.Length; i++) Box(this, book[i], 380 + i * 11, 54 - tall[i], 9, tall[i], 1);

        RadialGradientBrush light = new RadialGradientBrush(Color.FromArgb(170, 255, 214, 130), Color.FromArgb(0, 255, 214, 130));
        glow = Put(this, new Ellipse { Fill = light, Opacity = 0.35 }, 296, 20, 130, 130);

        me.RenderTransform = bob; me.Width = 60; me.Height = 60; SetLeft(me, 222); SetTop(me, 48); Children.Add(me);
        Box(me, "#D9482B", 4, 6, 52, 56, 16);
        Box(me, "#F6EFE0", 11, 15, 38, 24, 9);
        eyes[0] = Box(me, "#1D2B26", 20, 21, 5, 11, 2.5); eyes[1] = Box(me, "#1D2B26", 35, 21, 5, 11, 2.5);
        foreach (Rectangle e in eyes) { e.RenderTransformOrigin = new Point(0.5, 0.5); e.RenderTransform = new ScaleTransform(); }

        Box(this, "#6B4028", 186, 104, 210, 8, 2); Box(this, "#5A3520", 196, 112, 8, 40, 0); Box(this, "#5A3520", 378, 112, 8, 40, 0);
        Box(this, "#1D2B26", 284, 72, 46, 30, 3); screen = Box(this, "#5B8F7B", 287, 75, 40, 24, 1); Box(this, "#1D2B26", 302, 101, 10, 3, 0);
        Box(this, "#E8B84A", 359, 76, 4, 28, 0); Box(this, "#E8B84A", 351, 101, 20, 3, 1);
        Children.Add(new Polygon { Fill = B("#F3D488"), Points = new PointCollection { new Point(352, 60), new Point(370, 60), new Point(379, 78), new Point(343, 78) } });

        // A plant on the end of the desk.
        foreach (double turn in new[] { -48.0, -22, 4, 28, 52 })
            Put(this, new Ellipse { Fill = B(turn == 4 || turn == -48 ? "#7DBB7A" : "#5DA065"), RenderTransformOrigin = new Point(0.5, 1), RenderTransform = new RotateTransform(turn) }, 202, 78, 6, 17);
        Children.Add(new Polygon { Fill = B("#D98A5B"), Points = new PointCollection { new Point(197, 93), new Point(213, 93), new Point(211, 104), new Point(199, 104) } });
        Box(this, "#C4754A", 196, 92, 18, 3, 1);
        Tree();

        bubble = new TextBlock { Text = "?", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = B("#D9482B"), Background = B("#F6EFE0"), TextAlignment = TextAlignment.Center, Visibility = Visibility.Hidden };
        Put(this, bubble, 270, 18, 26, 28);

        Daylight();
        DispatcherTimer clock = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        clock.Tick += delegate { Daylight(); }; clock.Start();
        if (SystemParameters.ClientAreaAnimation)
        {
            DispatcherTimer blink = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.3) };
            blink.Tick += delegate
            {
                foreach (Rectangle e in eyes)
                    e.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 0.1, TimeSpan.FromMilliseconds(90)) { AutoReverse = true });
            };
            blink.Start();
            // Slow steps rather than a constant animation, so decorations cost next to nothing to run.
            int beat = 0;
            DispatcherTimer twinkle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.4) };
            twinkle.Tick += delegate
            {
                beat++;
                for (int i = 0; i < bulbs.Length; i++) bulbs[i].Opacity = (i + beat) % 2 == 0 ? 1 : 0.45;
                snore.Text = beat % 3 == 0 ? "" : beat % 3 == 1 ? "z" : "z z";
            };
            twinkle.Start();
        }
    }

    // ---- decorations ----

    readonly System.Windows.Shapes.Path[] bulbs = new System.Windows.Shapes.Path[4];
    readonly TextBlock snore = new TextBlock { Text = "z z", FontSize = 9, FontWeight = FontWeights.Bold, Foreground = B("#E9E2D0") };
    readonly Canvas tree = new Canvas();

    // Fairy lights the whole length of the wall, however wide the window is stretched.
    void Lights()
    {
        PathGeometry wire = new PathGeometry(); GeometryGroup[] set = new GeometryGroup[4];
        string[] colour = { "#FFD76A", "#FF7F6B", "#7FD0F0", "#8FE09A" };
        for (int i = 0; i < 4; i++) set[i] = new GeometryGroup();
        int n = 0;
        for (int x = -3595; x < 4100; x += 60)
        {
            PathFigure f = new PathFigure { StartPoint = new Point(x, 4) };
            f.Segments.Add(new QuadraticBezierSegment(new Point(x + 30, 20), new Point(x + 60, 4), true)); wire.Figures.Add(f);
            foreach (double at in new[] { 0.25, 0.5, 0.75 }) set[n++ % 4].Children.Add(new EllipseGeometry(new Point(x + 60 * at, 4 + 32 * at * (1 - at) + 2), 2, 2.6));
        }
        wire.Freeze();
        Children.Add(new System.Windows.Shapes.Path { Data = wire, Stroke = B("#1D3B30"), StrokeThickness = 1 });
        for (int i = 0; i < 4; i++) { set[i].Freeze(); bulbs[i] = new System.Windows.Shapes.Path { Data = set[i], Fill = B(colour[i]), Opacity = i % 2 == 0 ? 1 : 0.45 }; Children.Add(bulbs[i]); }
    }

    // Asleep on the windowsill.
    void Cat()
    {
        Put(this, new Ellipse { Fill = B("#E39A4B") }, 106, 84, 34, 14);
        Box(this, "#C97F35", 116, 84.5, 2.5, 6, 1); Box(this, "#C97F35", 122, 84, 2.5, 6, 1); Box(this, "#C97F35", 128, 85, 2.5, 5, 1);
        foreach (double x in new[] { 99.0, 107 }) Children.Add(new Polygon { Fill = B("#E39A4B"), Points = new PointCollection { new Point(x, 88), new Point(x + 2, 82), new Point(x + 5, 87) } });
        Put(this, new Ellipse { Fill = B("#E39A4B") }, 97, 85.5, 16, 12);
        Box(this, "#5A3520", 100, 91, 3.5, 1, 0.5); Box(this, "#5A3520", 106, 91, 3.5, 1, 0.5); Box(this, "#D9708A", 104, 93, 1.8, 1.4, 0.7);
        Box(this, "#C97F35", 112, 94, 30, 4, 2);
        SetLeft(snore, 82); SetTop(snore, 72); Children.Add(snore);
    }

    void Poster()
    {
        Box(this, "#16181D", 174, 22, 40, 52, 1); Box(this, "#FCEE0A", 175.5, 23.5, 37, 49, 0);
        Put(this, new Viewbox { Child = new TextBlock { Text = "CYBERPUNK", FontWeight = FontWeights.Black, FontStyle = FontStyles.Italic, Foreground = B("#16181D") } }, 177, 24, 34, 8);
        Put(this, new Ellipse { Fill = B("#FF3C6E") }, 185, 34, 18, 18);
        int[] tall = { 10, 17, 12, 21, 14, 19, 9 };
        for (int i = 0; i < tall.Length; i++)
        {
            Box(this, "#16181D", 175.5 + i * 37 / 7.0, 60 - tall[i], 37 / 7.0 + 0.2, tall[i], 0);
            Box(this, i % 2 == 0 ? "#22E0EE" : "#FCEE0A", 177.2 + i * 37 / 7.0, 62 - tall[i], 1.5, 1.5, 0);
        }
        Put(this, new Viewbox { Child = new TextBlock { Text = "2077", FontWeight = FontWeights.Black, FontStyle = FontStyles.Italic, Foreground = B("#D3122F") } }, 178, 60, 32, 12);
    }

    // The Christmas tree is up from 1 December to 6 January.
    void Tree()
    {
        Box(tree, "#5A3520", 24, 62, 8, 12, 0); Box(tree, "#B5473A", 18, 70, 20, 9, 2);
        int[] top = { 6, 20, 36 }, half = { 13, 20, 26 }, foot = { 28, 46, 65 };
        for (int i = 2; i >= 0; i--) tree.Children.Add(new Polygon { Fill = B(i == 1 ? "#4C9A5F" : "#418A54"), Points = new PointCollection { new Point(28, top[i]), new Point(28 + half[i], foot[i]), new Point(28 - half[i], foot[i]) } });
        string[] c = { "#FFD76A", "#FF7F6B", "#7FD0F0", "#FFD76A", "#FF7F6B", "#7FD0F0", "#E9E2D0" }; int[] bx = { 25, 32, 18, 35, 11, 25, 41 }, by = { 21, 36, 40, 53, 58, 57, 60 };
        for (int i = 0; i < c.Length; i++) Put(tree, new Ellipse { Fill = B(c[i]) }, bx[i], by[i], 4.5, 4.5);
        PointCollection star = new PointCollection();
        for (int i = 0; i < 10; i++) { double r = i % 2 == 0 ? 6 : 2.6, a = Math.PI * i / 5 - Math.PI / 2; star.Add(new Point(28 + r * Math.Cos(a), 6 + r * Math.Sin(a))); }
        tree.Children.Add(new Polygon { Fill = B("#FFE28A"), Points = star });
        SetLeft(tree, 410); SetTop(tree, 62); Children.Add(tree);
    }

    void Daylight()
    {
        DateTime day = DateTime.Today;
        tree.Visibility = day.Month == 12 || day.Month == 1 && day.Day <= 6 ? Visibility.Visible : Visibility.Hidden;
        int h = DateTime.Now.Hour;
        bool night = h < 6 || h >= 20, low = h == 6 || h == 7 || (h >= 17 && h < 20);
        sky.Fill = B(night ? "#16243F" : low ? "#EFA66B" : "#8CC7E8");
        sun.Fill = B(night ? "#F1EDDC" : "#FFE28A");
        foreach (Ellipse s in stars) s.Visibility = night ? Visibility.Visible : Visibility.Hidden;
    }

    public void SetMood(string mood)
    {
        bool active = mood == "think" || mood == "work";
        glow.Opacity = active ? 1 : mood == "ask" ? 0.7 : 0.35;
        screen.Fill = B(mood == "work" ? "#BFE8D4" : "#5B8F7B");
        bubble.Visibility = mood == "ask" ? Visibility.Visible : Visibility.Hidden;
        bob.BeginAnimation(TranslateTransform.YProperty, active && SystemParameters.ClientAreaAnimation
            ? new DoubleAnimation(0, -4, TimeSpan.FromMilliseconds(520)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() } : null);
    }
}
