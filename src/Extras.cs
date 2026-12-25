// The Usage page (what's left of the Claude plan, and today's tokens) and the Plug-ins page.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Dict = System.Collections.Generic.Dictionary<string, object>;
using Path = System.IO.Path;

partial class HouseWindow
{
    // ---- usage ----

    ScrollViewer usagePage, plugPage; Button usageTab, plugTab; StackPanel limitList, todayList;

    static TextBlock Head(string t) { return new TextBlock { Text = t, FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(2, 0, 0, 8) }; }
    static TextBlock Soft(string t) { return new TextBlock { Text = t, Foreground = Faint, FontSize = 12.5, TextWrapping = TextWrapping.Wrap }; }
    static Border Tile(UIElement e) { return new Border { Child = e, Background = Card, CornerRadius = new CornerRadius(14), Padding = new Thickness(16, 12, 16, 13), Margin = new Thickness(0, 0, 0, 8) }; }

    void BuildUsage()
    {
        StackPanel p = new StackPanel { Margin = new Thickness(18, 0, 18, 8), MaxWidth = Column }; usagePage = Page(p, "UsagePage", "Usage"); usagePage.Visibility = Visibility.Collapsed;
        limitList = new StackPanel(); todayList = new StackPanel();
        p.Children.Add(Head("What you have left")); p.Children.Add(limitList); p.Children.Add(new Border { Height = 10 }); p.Children.Add(Head("Tokens today")); p.Children.Add(todayList);
    }

    void FillUsage()
    {
        if (limitList.Children.Count == 0) limitList.Children.Add(Soft("Checking..."));
        if (todayList.Children.Count == 0) todayList.Children.Add(Soft("Counting..."));
        if (engine == null) { limitList.Children.Clear(); limitList.Children.Add(Soft("My engine isn't running, so I can't check. Send me a message and look again.")); }
        else Try(new Dict { { "type", "control_request" }, { "request_id", "usage" + (++counter) }, { "request", new Dict { { "subtype", "get_usage" }, { "skip_behaviors", true } } } });
        ThreadPool.QueueUserWorkItem(delegate
        {
            long[] t = CountTokens(Path.GetDirectoryName(PastChat.Folder), DateTime.Today);
            Dispatcher.BeginInvoke(new Action(delegate { ShowTokens(t); }));
        });
    }

    // The engine's answer to the question above.
    void UsageAnswer(Dict d)
    {
        Dict r = Json.Obj(d, "response"); if (!Json.Str(r, "request_id").StartsWith("usage")) return;
        ShowLimits(Json.Obj(Json.Obj(r, "response"), "rate_limits"), DateTimeOffset.Now);
    }

    static string When(DateTimeOffset t, DateTimeOffset now)
    {
        TimeSpan left = t - now; DateTime at = t.LocalDateTime; if (left <= TimeSpan.Zero) return "Resets any moment";
        string gap = left.TotalHours < 1 ? Math.Ceiling(left.TotalMinutes) + " min" : left.TotalHours < 24 ? (int)left.TotalHours + " h " + left.Minutes + " min" : (int)left.TotalDays + (left.TotalDays < 2 ? " day" : " days");
        return "Resets " + (at.Date == now.LocalDateTime.Date ? "at " : at.ToString("dddd d MMM", CultureInfo.InvariantCulture) + " at ") + at.ToString("HH:mm") + ", in " + gap;
    }

    void ShowLimits(Dict limits, DateTimeOffset now)
    {
        limitList.Children.Clear();
        string[][] kinds = { new[] { "five_hour", "This 5-hour session" }, new[] { "seven_day", "This week" }, new[] { "seven_day_opus", "Opus this week" }, new[] { "seven_day_sonnet", "Sonnet this week" } };
        foreach (string[] kind in kinds)
        {
            Dict l = Json.Obj(limits, kind[0]); object raw = Json.Get(l, "utilization"); if (raw == null) continue;
            int used = (int)Math.Round(Math.Max(0, Math.Min(100, Convert.ToDouble(raw, CultureInfo.InvariantCulture)))); bool low = used >= 90; DateTimeOffset at;
            StackPanel all = new StackPanel(); DockPanel top = new DockPanel();
            TextBlock left = new TextBlock { Text = (100 - used) + "% left", FontFamily = Big, FontSize = 22, FontWeight = FontWeights.SemiBold }; DockPanel.SetDock(left, Dock.Right); top.Children.Add(left);
            top.Children.Add(new TextBlock { Text = kind[1], VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }); all.Children.Add(top);
            Grid bar = new Grid { Height = 8, Margin = new Thickness(0, 8, 0, 8) };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(used, GridUnitType.Star) }); bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100 - used, GridUnitType.Star) });
            Border back = new Border { Background = Mono, CornerRadius = new CornerRadius(4) }, full = new Border { Background = low ? Coral : Green, CornerRadius = new CornerRadius(4) }; Grid.SetColumnSpan(back, 2); bar.Children.Add(back); bar.Children.Add(full);
            all.Children.Add(bar);
            string when = DateTimeOffset.TryParse(Json.Str(l, "resets_at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out at) ? When(at, now) : "";
            all.Children.Add(Soft(used + "% used" + (low ? ", nearly out" : "") + (when.Length > 0 ? ". " + when : "")));
            Border tile = Tile(all); tile.Tag = kind[1] + ": " + left.Text; AutomationProperties.SetName(tile, (string)tile.Tag); limitList.Children.Add(tile);
        }
        limitList.Children.Add(Soft(limitList.Children.Count == 0 ? "Claude didn't tell me your limits just now. Click Usage again in a moment." : "Claude has no daily limit. It has a 5-hour one and a weekly one, shared with the Claude app and website."));
    }

    // Every reply Claude has given on this PC that day: written, newly read, read again from memory, and how many replies.
    // A reply is saved in several pieces that repeat its count, so each is counted once.
    static long[] CountTokens(string folder, DateTime day)
    {
        Dictionary<string, long[]> seen = new Dictionary<string, long[]>(); string[] files; try { files = Directory.GetFiles(folder, "*.jsonl", SearchOption.AllDirectories); } catch { files = new string[0]; }
        foreach (string f in files)
            try
            {
                if (File.GetLastWriteTime(f) < day) continue;
                using (FileStream s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (StreamReader r = new StreamReader(s, Encoding.UTF8))
                {
                    string line;
                    while ((line = r.ReadLine()) != null)
                    {
                        if (!line.Contains("\"type\":\"assistant\"") || !line.Contains("\"usage\"")) continue;
                        Dict d = Json.Read(line), m = Json.Obj(d, "message"), u = Json.Obj(m, "usage"); DateTimeOffset at; string id = Json.Str(m, "id");
                        if (u == null || id.Length == 0 || !DateTimeOffset.TryParse(Json.Str(d, "timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.None, out at) || at.LocalDateTime.Date != day.Date) continue;
                        long[] n = { Num(u, "output_tokens"), Num(u, "input_tokens") + Num(u, "cache_creation_input_tokens"), Num(u, "cache_read_input_tokens") }, was;
                        if (!seen.TryGetValue(id, out was) || n[0] >= was[0]) seen[id] = n;
                    }
                }
            }
            catch { }
        return new[] { seen.Values.Sum(v => v[0]), seen.Values.Sum(v => v[1]), seen.Values.Sum(v => v[2]), seen.Count };
    }
    static long Num(Dict d, string k) { object v = Json.Get(d, k); return v == null ? 0 : Convert.ToInt64(v, CultureInfo.InvariantCulture); }
    static string Brief(long n) { return n < 1000 ? n.ToString() : n < 999500 ? (n / 1000.0).ToString(n < 9950 ? "0.0" : "0", CultureInfo.InvariantCulture) + "k" : (n / 1000000.0).ToString(n < 9950000 ? "0.0" : "0", CultureInfo.InvariantCulture) + "M"; }

    void ShowTokens(long[] t)
    {
        todayList.Children.Clear(); System.Windows.Controls.Primitives.UniformGrid row = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(0, 0, -8, 0) };
        string[] names = { "Written", "Read", "Re-read" }, tips = { "What I wrote: replies, commands, code and thinking", "New things I read: your messages, files and results", "Earlier parts of the chat I went over again. These use up far less of your plan." };
        for (int i = 0; i < 3; i++)
        {
            StackPanel s = new StackPanel(); s.Children.Add(Soft(names[i])); s.Children.Add(new TextBlock { Text = Brief(t[i]), FontFamily = Big, FontSize = 22, FontWeight = FontWeights.SemiBold });
            Border b = Tile(s); b.Margin = new Thickness(0, 0, 8, 8); b.ToolTip = t[i].ToString("N0") + " tokens. " + tips[i]; row.Children.Add(b);
        }
        todayList.Children.Add(row);
        todayList.Children.Add(Soft(t[3].ToString("N0") + (t[3] == 1 ? " reply" : " replies") + " from Claude on this PC since midnight, counting each step of a job. Re-read is the chat so far, gone over again each step. It's a big number, but it uses up far less of your plan."));
    }

    // ---- plug-ins ----

    TextBox plugSearch; StackPanel plugMine, plugFound; TextBlock plugNews; List<Dict> plugHave, plugAll = new List<Dict>(); bool plugBusy;

    void BuildPlugins()
    {
        StackPanel p = new StackPanel { Margin = new Thickness(18, 0, 18, 8), MaxWidth = Column }; plugPage = Page(p, "PluginsPage", "Plug-ins"); plugPage.Visibility = Visibility.Collapsed;
        p.Children.Add(new Border { Child = new TextBlock { Text = "A plug-in can run things on your PC without me asking you first, so only add ones from people you trust.", TextWrapping = TextWrapping.Wrap, FontSize = 13 }, Background = Mono, CornerRadius = new CornerRadius(14), Padding = new Thickness(16, 11, 16, 12), Margin = new Thickness(0, 0, 0, 12) });
        plugNews = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Green, Margin = new Thickness(2, 0, 0, 10), Visibility = Visibility.Collapsed }; AutomationProperties.SetLiveSetting(plugNews, AutomationLiveSetting.Polite); p.Children.Add(plugNews);
        p.Children.Add(Head("Yours")); plugMine = new StackPanel { Margin = new Thickness(0, 0, 0, 12) }; p.Children.Add(plugMine);
        p.Children.Add(Head("Find more")); plugSearch = Field("Search plug-ins", "", 0); plugSearch.Margin = new Thickness(0, 0, 0, 8); plugSearch.TextChanged += delegate { FindPlugins(); }; p.Children.Add(plugSearch);
        plugFound = new StackPanel(); p.Children.Add(plugFound);
    }

    void PlugNews(string t, bool bad) { plugNews.Text = t; plugNews.Foreground = bad ? Coral : Green; plugNews.Visibility = t.Length > 0 ? Visibility.Visible : Visibility.Collapsed; }

    // Runs the engine's own plug-in commands, away from the window so it doesn't freeze.
    static int PluginCommand(string args, out string said)
    {
        ProcessStartInfo si = new ProcessStartInfo(Engine.Find(), "plugin " + args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
        foreach (string k in si.EnvironmentVariables.Keys.Cast<string>().ToArray()) if (k.StartsWith("claudecode", StringComparison.OrdinalIgnoreCase) || k.StartsWith("claude_code_", StringComparison.OrdinalIgnoreCase)) si.EnvironmentVariables.Remove(k);
        using (Process p = Process.Start(si))
        {
            p.StandardInput.Close(); System.Threading.Tasks.Task<string> wrong = p.StandardError.ReadToEndAsync(), good = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(120000)) { try { p.Kill(); } catch { } said = "It took too long."; return -1; }
            said = good.Result; if (p.ExitCode != 0) said = (wrong.Result + "\n" + said).Trim(); return p.ExitCode;
        }
    }

    void LoadPlugins()
    {
        if (plugHave == null) { plugMine.Children.Clear(); plugMine.Children.Add(Soft("Looking...")); plugFound.Children.Clear(); }
        ThreadPool.QueueUserWorkItem(delegate
        {
            string said = ""; int code = -1; Dict d = null; try { code = PluginCommand("list --json --available", out said); if (code == 0) d = Json.Read(said); } catch (Exception x) { said = x.Message; }
            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (d == null) { if (plugHave == null) { plugMine.Children.Clear(); plugMine.Children.Add(Soft("I couldn't get the list. " + PastChat.Short(said, 200))); } return; }
                FillPlugins(d);
            }));
        });
    }

    static List<Dict> Dicts(object o) { return (o as object[] ?? new object[0]).OfType<Dict>().ToList(); }

    void FillPlugins(Dict d)
    {
        plugHave = Dicts(Json.Get(d, "installed")).Where(p => !Json.Str(p, "id").EndsWith("@builtin")).ToList(); plugAll = Dicts(Json.Get(d, "available"));
        plugMine.Children.Clear(); if (plugHave.Count == 0) plugMine.Children.Add(Soft("You haven't added any yet."));
        foreach (Dict have in plugHave)
        {
            string id = Json.Str(have, "id"), name = NameOf(have); bool on = Json.Get(have, "enabled") as bool? == true; Dict more = plugAll.FirstOrDefault(p => Json.Str(p, "pluginId") == id);
            Button flip = MakeButton(on ? "Turn off" : "Turn on", Mono, Ink, "FlipPlugin", 14), drop = Twice("Remove", "Sure?", Brushes.Transparent, Coral, "RemovePlugin", delegate { ChangePlugin("uninstall", id, name + " is gone."); });
            flip.Click += delegate { ChangePlugin(on ? "disable" : "enable", id, name + (on ? " is off." : " is on.")); };
            plugMine.Children.Add(PlugTile(name + (on ? "" : " (off)"), Json.Str(have, "summary").Length > 0 ? Json.Str(have, "summary") : Json.Str(more, "description"), "", flip, drop));
        }
        FindPlugins();
    }

    static string NameOf(Dict p) { string s = Json.Str(p, "displayName"); if (s.Length == 0) s = Json.Str(p, "name"); if (s.Length == 0) s = Json.Str(p, "id").Split('@')[0]; return s; }
    // Who really publishes it: taken from where the files come from, not from what the plug-in says about itself.
    static string Maker(Dict p) { Dict s = Json.Obj(p, "source"); string from = Json.Str(s, "url") + Json.Str(s, "repo"); Match m = Regex.Match(from, @"^(?:https://github\.com/)?([\w.-]+)/[\w.-]+/?$"); return m.Success ? m.Groups[1].Value : ""; }

    void FindPlugins()
    {
        plugFound.Children.Clear(); if (plugHave == null) return; string find = plugSearch.Text.Trim(); HashSet<string> have = new HashSet<string>(plugHave.Select(p => Json.Str(p, "id")));
        Func<string, bool> has = delegate(string s) { return s.IndexOf(find, StringComparison.OrdinalIgnoreCase) >= 0; };
        List<Dict> hits = plugAll.Where(p => !have.Contains(Json.Str(p, "pluginId")) && (find.Length == 0 ? Maker(p) == "anthropics" : has(NameOf(p)) || has(Json.Str(p, "description"))))
            .OrderBy(p => find.Length > 0 && !has(NameOf(p))).ThenBy(p => Maker(p) != "anthropics").ToList();
        plugFound.Children.Add(new TextBlock { Text = find.Length == 0 ? "Made by Anthropic, who make Claude. Search to see all " + plugAll.Count.ToString("N0") + "." : hits.Count == 0 ? "Nothing matches that." : hits.Count > 20 ? "The first 20 of " + hits.Count.ToString("N0") + "." : hits.Count + " found.", Foreground = Faint, FontSize = 12.5, Margin = new Thickness(2, 0, 0, 8), TextWrapping = TextWrapping.Wrap });
        foreach (Dict hit in hits.Take(20))
        {
            string id = Json.Str(hit, "pluginId"), name = NameOf(hit), by = Maker(hit);
            plugFound.Children.Add(PlugTile(name, Json.Str(hit, "description"), by == "anthropics" ? "By Anthropic" : by.Length > 0 ? "By " + by + " on GitHub" : "Maker not known", Twice("Add", "Sure?", Mono, Green, "AddPlugin", delegate { ChangePlugin("install", id, name + " is added."); })));
        }
    }

    Border PlugTile(string name, string about, string by, params Button[] buttons)
    {
        DockPanel all = new DockPanel(); StackPanel side = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, -4, 0) }; DockPanel.SetDock(side, Dock.Right); all.Children.Add(side);
        foreach (Button b in buttons) { b.FontSize = 13; b.IsEnabled = !plugBusy; AutomationProperties.SetName(b, b.Content + " " + name); side.Children.Add(b); }
        StackPanel words = new StackPanel(); words.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (about.Length > 0) words.Children.Add(Soft(PastChat.Short(about, 170)));
        if (by.Length > 0) words.Children.Add(new TextBlock { Text = by, FontSize = 12, Foreground = Green, Margin = new Thickness(0, 3, 0, 0) });
        all.Children.Add(words); Border t = Tile(all); t.Tag = name; return t;
    }

    // A worded button that wants a second click.
    static Button Twice(string first, string then, Brush back, Brush fore, string id, Action act)
    {
        Button b = MakeButton(first, back, fore, id, 14); bool asked = false;
        b.Click += delegate { if (asked) act(); else { asked = true; b.Content = then; } }; b.MouseLeave += delegate { asked = false; b.Content = first; }; return b;
    }

    void ChangePlugin(string verb, string id, string done)
    {
        if (plugBusy || !Regex.IsMatch(id, @"^[\w.][\w.-]*@[\w.][\w.-]*$")) return; // nothing that could be read as another instruction
        plugBusy = true; PlugNews(verb == "install" ? "Adding it..." : "One moment...", false); foreach (StackPanel l in new[] { plugMine, plugFound }) l.IsEnabled = false;
        ThreadPool.QueueUserWorkItem(delegate
        {
            string said = ""; int code = -1; try { code = PluginCommand(verb + " " + id, out said); } catch (Exception x) { said = x.Message; }
            Dispatcher.BeginInvoke(new Action(delegate
            {
                plugBusy = false; foreach (StackPanel l in new[] { plugMine, plugFound }) l.IsEnabled = true;
                if (code == 0) { PlugNews(done + (busy ? " It counts from my next job." : ""), false); LoadPlugins(); Restart(); }
                else if (Regex.IsMatch(said, @"\bgit\b.*not found|not found.*\bgit\b|install git", RegexOptions.IgnoreCase | RegexOptions.Singleline)) PlugNews("That needs a free tool called Git, which isn't on your PC. Ask me and I'll set it up.", true);
                else PlugNews("That didn't work. " + PastChat.Short(said, 300), true);
            }));
        });
    }
}