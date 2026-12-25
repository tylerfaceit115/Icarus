// Scheduled jobs, Windows notifications, and cards for things Icarus has made.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Dict = System.Collections.Generic.Dictionary<string, object>;
using Path = System.IO.Path;

// When a job should run. Times are the PC's own.
static class Schedule
{
    public static readonly string[] Kinds = { "daily", "weekdays", "weekly", "once" };
    const string Stamp = "yyyy-MM-dd HH:mm";
    public static string Write(DateTime t) { return t.ToString(Stamp, CultureInfo.InvariantCulture); }
    static DateTime Read(string s) { DateTime t; return DateTime.TryParseExact(s, Stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out t) ? t : DateTime.MaxValue; }

    public static bool Time(string s, out TimeSpan t)
    {
        t = TimeSpan.Zero; Match m = Regex.Match((s ?? "").Trim(), @"^(\d{1,2})(?:[:.](\d{2}))?\s*(am|pm)?$", RegexOptions.IgnoreCase); if (!m.Success) return false;
        int h = int.Parse(m.Groups[1].Value), n = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0; string half = m.Groups[3].Value.ToLowerInvariant();
        if (half.Length > 0) { if (h < 1 || h > 12) return false; h = h % 12 + (half == "pm" ? 12 : 0); }
        if (h > 23 || n > 59) return false;
        t = new TimeSpan(h, n, 0); return true;
    }

    // "first" is the first moment it may run: the date decides which weekday "weekly" means, and which day "once" means.
    // Due when a planned time has come since the last run. Several missed ones, with the app closed, count as one.
    public static bool Due(Dict job, DateTime now)
    {
        TimeSpan at; if (Json.Get(job, "on") as bool? != true || !Time(Json.Str(job, "at"), out at)) return false;
        DateTime first = Read(Json.Str(job, "first")), last = Json.Str(job, "last").Length > 0 ? Read(Json.Str(job, "last")) : DateTime.MinValue; string kind = Json.Str(job, "when");
        if (first == DateTime.MaxValue || last == DateTime.MaxValue || !Kinds.Contains(kind)) return false;
        for (int back = 0; back < 8; back++)
        {
            DateTime t = now.Date.AddDays(-back) + at;
            if (kind == "once") t = first.Date + at;
            if (t > now || t < first || t <= last) continue;
            if (kind == "weekdays" && (t.DayOfWeek == DayOfWeek.Saturday || t.DayOfWeek == DayOfWeek.Sunday) || kind == "weekly" && t.DayOfWeek != first.DayOfWeek) continue;
            return true;
        }
        return false;
    }

    // A new job's first moment: now, or tomorrow if a one-off or weekly time has already gone by today.
    public static DateTime First(string kind, TimeSpan at, DateTime now) { return now.Date + at > now || kind == "daily" || kind == "weekdays" ? now : now.Date.AddDays(kind == "once" ? 1 : 7); }

    public static string Say(Dict job)
    {
        DateTime f = Read(Json.Str(job, "first")); string at = Json.Str(job, "at"), kind = Json.Str(job, "when");
        return (kind == "daily" ? "Every day" : kind == "weekdays" ? "Weekdays" : f == DateTime.MaxValue ? "Not sure when" : kind == "weekly" ? "Every " + f.ToString("dddd") : "Once, on " + f.ToString("d MMM")) + " at " + at;
    }
}

partial class HouseWindow
{
    // ---- the Jobs page ----

    ScrollViewer jobsPage; StackPanel jobList; Button jobsTab; bool scheduledRun; DateTime lastTouched = DateTime.UtcNow, busySince = DateTime.UtcNow;
    string JobsFile { get { return Path.Combine(house, "jobs.txt"); } }

    List<Dict> Jobs() { return (Json.Get(ReadStore(JobsFile), "jobs") as object[] ?? new object[0]).OfType<Dict>().ToList(); }
    void SaveJobs(List<Dict> all) { SaveStore(JobsFile, new Dict { { "jobs", all.ToArray() } }); }
    void ChangeJob(string id, Action<Dict> how) { List<Dict> all = Jobs(); Dict j = all.FirstOrDefault(x => Json.Str(x, "id") == id); if (j != null) { how(j); SaveJobs(all); } FillJobs(); }

    void BuildJobs()
    {
        StackPanel page = new StackPanel { Margin = new Thickness(18, 0, 18, 8), MaxWidth = Column }; jobsPage = Page(page, "JobsPage", "Scheduled jobs"); jobsPage.Visibility = Visibility.Collapsed;
        StackPanel form = new StackPanel();
        form.Children.Add(new TextBlock { Text = "What should I do?", FontWeight = FontWeights.SemiBold });
        TextBox what = Field("What should I do?", "", 62); form.Children.Add(what);
        WrapPanel row = new WrapPanel(); int kind = 0; string[] names = { "Every day", "Weekdays", "Once a week", "Just once" };
        Button when = MakeButton(names[0], Card, Ink, "JobWhen", 14); when.ToolTip = "Click to change"; when.Margin = new Thickness(0, 0, 8, 6);
        when.Click += delegate { kind = (kind + 1) % 4; when.Content = names[kind]; };
        TextBox at = Field("Time", "09:00", 0); at.Width = 78; at.Margin = new Thickness(0, 0, 8, 6);
        Button add = MakeButton("Add job", Fill, Brushes.White, "AddJob", 14); add.Margin = new Thickness(0, 0, 0, 6);
        TextBlock wrong = new TextBlock { Foreground = Coral, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6), Visibility = Visibility.Collapsed };
        Action<string> oops = delegate(string why) { wrong.Text = why; wrong.Visibility = why.Length > 0 ? Visibility.Visible : Visibility.Collapsed; };
        add.Click += delegate
        {
            TimeSpan t; if (what.Text.Trim().Length == 0) { oops("Tell me what to do first."); return; }
            if (!Schedule.Time(at.Text, out t)) { oops("I need a time like 09:00 or 6pm."); return; }
            string k = Schedule.Kinds[kind]; List<Dict> all = Jobs();
            all.Add(new Dict { { "id", Guid.NewGuid().ToString("N") }, { "what", what.Text.Trim() }, { "at", t.ToString(@"hh\:mm") }, { "when", k }, { "first", Schedule.Write(Schedule.First(k, t, DateTime.Now)) }, { "last", "" }, { "on", true } });
            // A daily job set up after its time today starts tomorrow.
            SaveJobs(all); what.Clear(); oops(""); FillJobs();
        };
        row.Children.Add(when); row.Children.Add(at); row.Children.Add(add); form.Children.Add(row); form.Children.Add(wrong);
        page.Children.Add(new Border { Child = form, Background = Mono, CornerRadius = new CornerRadius(16), Padding = new Thickness(16, 12, 16, 6), Margin = new Thickness(0, 0, 0, 10) });
        jobList = new StackPanel(); page.Children.Add(jobList);
        page.Children.Add(new TextBlock { Text = "I have to be open for these to run. If I was closed, I'll catch up when you next open me. I don't read the answers aloud.", Foreground = Faint, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 6, 4, 0) });
    }

    void FillJobs()
    {
        jobList.Children.Clear();
        foreach (Dict job in Jobs())
        {
            string id = Json.Str(job, "id"); bool on = Json.Get(job, "on") as bool? == true;
            StackPanel words = new StackPanel();
            words.Children.Add(new TextBlock { Text = Json.Str(job, "what"), TextWrapping = TextWrapping.Wrap, MaxHeight = 60, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = on ? Ink : Faint });
            words.Children.Add(new TextBlock { Text = Schedule.Say(job) + (on ? "" : " (off)"), Foreground = Faint, FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0) });
            StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Button run = IconButton("\uE768", Brushes.Transparent, Green, "RunJob", "Do it now"), flip = IconButton(on ? "\uE769" : "\uE73E", Brushes.Transparent, Faint, "FlipJob", on ? "Switch it off" : "Switch it on"), drop = IconButton("\uE74D", Brushes.Transparent, Faint, "DropJob", "Remove this job");
            string what = Json.Str(job, "what");
            run.Click += delegate { if (busy) Small("I'm in the middle of something"); else { ShowTab(false); RunJob(what); } };
            flip.Click += delegate { ChangeJob(id, delegate(Dict j) { j["on"] = !on; if (!on) { TimeSpan t; Schedule.Time(Json.Str(j, "at"), out t); j["first"] = Schedule.Write(Schedule.First(Json.Str(j, "when"), t, DateTime.Now)); } }); };
            SureButton(drop, delegate { SaveJobs(Jobs().Where(j => Json.Str(j, "id") != id).ToList()); FillJobs(); });
            foreach (Button b in new[] { run, flip, drop }) { b.Width = b.Height = 32; buttons.Children.Add(b); }
            DockPanel line = new DockPanel(); DockPanel.SetDock(buttons, Dock.Right); line.Children.Add(buttons); line.Children.Add(words);
            jobList.Children.Add(new Border { Child = line, Tag = what, Background = Card, CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 9, 6, 10), Margin = new Thickness(0, 0, 0, 6) });
        }
    }

    // The first click asks "Sure?", the second does it.
    static void SureButton(Button b, Action act)
    {
        object icon = b.Content; bool asked = false;
        b.Click += delegate { if (asked) { act(); return; } asked = true; b.Content = "Sure?"; b.FontFamily = new FontFamily("Segoe UI"); b.FontSize = 11; b.Foreground = Coral; };
        b.MouseLeave += delegate { if (!asked) return; asked = false; b.Content = icon; b.FontFamily = Icons; b.FontSize = 15; b.Foreground = Faint; };
    }

    void WatchJobs()
    {
        // Never cuts in while the user is typing, talking or being talked to.
        if (busy || talking || holding != null || engine == null || editing != null || box.Text.Length > 0 || attached.Count > 0 || (DateTime.UtcNow - lastTouched).TotalSeconds < 45) return;
        Dict due = Jobs().FirstOrDefault(j => Schedule.Due(j, DateTime.Now)); if (due == null) return;
        ChangeJob(Json.Str(due, "id"), delegate(Dict j) { j["last"] = Schedule.Write(DateTime.Now); if (Json.Str(j, "when") == "once") j["on"] = false; });
        RunJob(Json.Str(due, "what"));
    }

    void RunJob(string what)
    {
        if (engine == null) StartEngine(true);
        if (engine == null || what.Length == 0) return;
        Small("Scheduled job, " + DateTime.Now.ToString("HH:mm")); ShowUser(what); byVoice = false; scheduledRun = true; Deliver("[scheduled] " + what);
    }

    // ---- when a job ends ----

    string lastAnswer = ""; readonly List<string> made = new List<string>();

    void JobDone(bool worked)
    {
        if (worked) { FinishMeter(); ShowMade(); }
        if (pageNow == 3) FillUsage();
        if (worked && (scheduledRun || (DateTime.UtcNow - busySince).TotalSeconds > 15)) Tell("Icarus has finished", lastAnswer);
        scheduledRun = false; made.Clear(); lastTouched = DateTime.UtcNow;
        if (restartLater) Restart();
    }

    System.Windows.Forms.NotifyIcon bell;
    void Tell(string title, string text)
    {
        if (!IsLoaded || IsActive) return;
        try
        {
            if (bell == null)
            {
                bell = new System.Windows.Forms.NotifyIcon { Icon = System.Drawing.Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location), Text = "Icarus" };
                EventHandler up = delegate { WindowState = WindowState.Normal; Activate(); box.Focus(); };
                bell.BalloonTipClicked += up; bell.Click += up;
            }
            bell.Visible = true; text = PastChat.Short(Spoken(text), 180);
            bell.ShowBalloonTip(6000, title, text.Length > 0 ? text : "Have a look when you're ready.", System.Windows.Forms.ToolTipIcon.None);
        }
        catch { }
    }
    void HideBell() { if (bell != null) { bell.Visible = false; bell.Dispose(); bell = null; } }

    // ---- swapping over to a new version by itself ----

    public bool HandedOver; bool swapping, updated; string refused = ""; DateTime backgroundSince; readonly HashSet<string> background = new HashSet<string>();
    public static string Exe { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "J.exe"); } }
    static string Version() { try { return File.Exists(Exe) ? File.GetLastWriteTimeUtc(Exe).Ticks.ToString() : ""; } catch { return ""; } }
    readonly string mine = Version(); // the version running now
    public static string UpName(string pid) { return "J-up-" + pid; }

    // Commands still running after a reply would be cut off by closing, so they hold the swap back (for half an hour at most).
    void StillRunning(Dict d)
    {
        string kind = Json.Str(d, "subtype"), id = Json.Str(d, "task_id");
        if (kind == "task_started") { background.Add(id); backgroundSince = DateTime.UtcNow; }
        else if (kind == "task_notification") background.Remove(id); else if (kind == "background_tasks_changed" && Json.Get(d, "tasks") is object[]) { background.Clear(); foreach (Dict k in ((object[])Json.Get(d, "tasks")).OfType<Dict>()) background.Add(Json.Str(k, "task_id")); }
    }

    // Nobody typing, talking or being talked to, and nothing half done.
    bool Quiet()
    {
        if (background.Count > 0 && (DateTime.UtcNow - backgroundSince).TotalMinutes < 30) return false;
        return !busy && !plugBusy && !talking && holding == null && asks.Count == 0 && editing == null && box.Text.Length == 0 && attached.Count == 0 && OwnedWindows.Count == 0
            && !(Keyboard.FocusedElement is TextBox && Keyboard.FocusedElement != box) && (ears == null || !ears.Busy)
            && DateTime.UtcNow > followUntil && (DateTime.UtcNow - lastTouched).TotalSeconds > 5;
    }

    void WatchVersion()
    {
        DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        t.Tick += delegate { string v = Version(); if (!swapping && v.Length > 0 && v != mine && v != refused && Quiet()) Swap(v); };
        t.Start(); Closing += delegate { t.Stop(); };
    }

    // Opens the new version out of sight. This one only closes once that one says it is up; if it never does, this one stays.
    void Swap(string version)
    {
        swapping = true; int page = pageNow;
        Rect r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds; string pid = Process.GetCurrentProcess().Id.ToString();
        string args = string.Join(" ", new[] { "--after", pid, N(r.Left), N(r.Top), N(r.Width), N(r.Height), WindowState.ToString(), page.ToString(), IsActive ? "active" : "behind" });
        System.Threading.ThreadPool.QueueUserWorkItem(delegate
        {
            bool up = false; Process p = null;
            try
            {
                using (System.Threading.EventWaitHandle ready = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.ManualReset, UpName(pid)))
                {
                    p = Process.Start(new ProcessStartInfo(Exe, args) { UseShellExecute = false });
                    for (int i = 0; i < 100 && !up && !p.HasExited; i++) up = ready.WaitOne(200);
                }
            }
            catch { }
            Dispatcher.BeginInvoke(new Action(delegate
            {
                Program.Trace("new one ready: " + up + ", quiet: " + Quiet()); if (up && Quiet()) { HandedOver = true; Close(); return; }
                try { if (p != null && !p.HasExited) p.Kill(); } catch { }
                swapping = false; if (up) return; // something started meanwhile: try again when it's quiet
                refused = version; Note("There's a new version of me, but it wouldn't open, so I'm still the old one.");
            }));
        });
    }
    static string N(double d) { return ((int)Math.Round(d)).ToString(CultureInfo.InvariantCulture); }

    // The new version starts just where the old one was.
    public void TakeOver(string[] a)
    {
        updated = true; int x, y, w, h, page; WindowState s; if (a.Length < 9) return;
        if (int.TryParse(a[2], out x) && int.TryParse(a[3], out y) && int.TryParse(a[4], out w) && int.TryParse(a[5], out h) && w > 0 && h > 0) { Left = x; Top = y; Width = w; Height = h; }
        if (Enum.TryParse(a[6], out s)) WindowState = s;
        ShowActivated = a[8] == "active"; int.TryParse(a[7], out page);
        if (page > 0 && page < 5) Loaded += delegate { Dispatcher.BeginInvoke(new Action(delegate { OpenPage(page); })); }; // once the engine is up
    }

    // ---- things Icarus has made ----

    // Kinds of file that are safe to open with one click. Programs and scripts are never on this list.
    static readonly string[] Openable = ".html .htm .svg .md .txt .csv .json .pdf .png .jpg .jpeg .gif .webp .bmp .docx .xlsx .pptx .mp3 .wav .mp4".Split(' ');

    static List<string> MadeFiles(IEnumerable<string> written, string answer, DateTime since, string house)
    {
        List<string> all = new List<string>(written); foreach (Match m in Regex.Matches(answer ?? "", @"`([A-Za-z]:\\[^`\r\n]+)`")) all.Add(m.Groups[1].Value);
        List<string> good = new List<string>();
        foreach (string f in all)
            try
            {
                string full = Path.GetFullPath(f);
                if (full.StartsWith(@"\\") || !Openable.Contains(Path.GetExtension(full).ToLowerInvariant()) || !File.Exists(full) || File.GetLastWriteTimeUtc(full) < since) continue;
                if (full.StartsWith(house + "\\", StringComparison.OrdinalIgnoreCase) || full.IndexOf(@"\.claude\", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (!good.Contains(full, StringComparer.OrdinalIgnoreCase)) good.Add(full);
            }
            catch { }
        return good.Take(4).ToList();
    }

    void ShowMade() { foreach (string f in MadeFiles(made, lastAnswer, busySince.AddSeconds(-2), house)) AddChat(MadeCard(f)); }

    Border MadeCard(string file)
    {
        StackPanel all = new StackPanel(); Image i = IsPicture(file) ? Thumb(file, 170) : null;
        if (i != null) { i.HorizontalAlignment = HorizontalAlignment.Left; i.Margin = new Thickness(0, 0, 0, 8); all.Children.Add(i); }
        string kind = Path.GetExtension(file).ToLowerInvariant();
        if (kind == ".md" || kind == ".txt" || kind == ".csv")
            try { string t = File.ReadAllText(file); all.Children.Add(new TextBlock { Text = t.Length > 400 ? t.Substring(0, 400) + "..." : t, FontSize = 12.5, Foreground = Faint, TextWrapping = TextWrapping.Wrap, MaxHeight = 110, Margin = new Thickness(0, 0, 0, 8) }); } catch { }
        DockPanel row = new DockPanel(); Button open = MakeButton("Open", Fill, Brushes.White, "OpenMade", 14), where = MakeButton("Show in folder", Brushes.Transparent, Green, "WhereMade", 14);
        open.Click += delegate { OpenMade(file); }; where.Click += delegate { try { Process.Start("explorer.exe", "/select,\"" + file + "\""); } catch { } };
        DockPanel.SetDock(open, Dock.Right); DockPanel.SetDock(where, Dock.Right); row.Children.Add(open); row.Children.Add(where);
        row.Children.Add(new TextBlock { Text = Path.GetFileName(file), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = file });
        all.Children.Add(row);
        return new Border { Child = all, Tag = "Made: " + file, Background = Card, BorderBrush = Green, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 9, 8, 9), Margin = new Thickness(0, 4, 36, 6) };
    }

    // Web pages and drawings open in a clean window of their own; the rest in whatever the user normally uses.
    void OpenMade(string file)
    {
        try
        {
            string edge = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe");
            if (Regex.IsMatch(file, @"\.(html?|svg)$", RegexOptions.IgnoreCase) && File.Exists(edge)) Process.Start(edge, "--app=\"" + new Uri(file).AbsoluteUri + "\"");
            else Process.Start(file);
        }
        catch (Exception x) { Note("I couldn't open that: " + x.Message); }
    }
}
