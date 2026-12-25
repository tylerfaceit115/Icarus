// Reading back what was said before, files and pictures the user hands over, and copying replies.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Dict = System.Collections.Generic.Dictionary<string, object>;
using Path = System.IO.Path;

// Before: the reply this message followed, so the chat can be taken back to there. Empty for the very first message; null if it can't be done.
class Said { public bool ByUser; public string Text, Before; public List<string> Files; }

// One saved conversation, read from the engine's own record of it.
class PastChat
{
    public string Id, Title = ""; public DateTime When; public readonly List<Said> Lines = new List<Said>();

    public static string Folder
    {
        get
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, @".claude\projects", Regex.Replace(home, "[^A-Za-z0-9]", "-"));
        }
    }

    public static PastChat Load(string file)
    {
        PastChat c = new PastChat { Id = Path.GetFileNameWithoutExtension(file), When = File.GetLastWriteTime(file) };
        string answer = null, before = ""; bool tools = false;
        using (FileStream f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (StreamReader r = new StreamReader(f, Encoding.UTF8))
        {
            string line;
            while ((line = r.ReadLine()) != null)
            {
                bool title = line.Contains("\"type\":\"ai-title\"");
                if (!title && !line.Contains("\"type\":\"user\"") && !line.Contains("\"type\":\"assistant\"") && !line.Contains("\"queued_command\"")) continue;
                if (line.Contains("\"type\":\"tool_result\"")) continue;
                Dict d = Json.Read(line); if (d == null) continue;
                string type = Json.Str(d, "type");
                if (type == "ai-title") { c.Title = Json.Str(d, "aiTitle"); continue; }
                if (True(d, "isCompactSummary")) { foreach (Said l in c.Lines) l.Before = null; before = null; } // summarised: too far back to return to
                if (True(d, "isSidechain") || True(d, "isMeta") || True(d, "isCompactSummary")) continue;
                if (type == "user" || type == "attachment")
                {
                    string said = type == "user" ? Words(Json.Get(Json.Obj(d, "message"), "content"))
                        : Json.Str(Json.Obj(d, "attachment"), "type") == "queued_command" ? Words(Json.Get(Json.Obj(d, "attachment"), "prompt")) : "";
                    List<string> files = FilesIn(said); said = Clean(said); if (said.Length == 0) continue;
                    if (answer != null) c.Lines.Add(new Said { Text = answer });
                    answer = null; tools = false;
                    c.Lines.Add(new Said { ByUser = true, Text = said, Before = type == "user" ? before : null, Files = files });
                }
                else if (type == "assistant")
                {
                    object[] parts = Json.Get(Json.Obj(d, "message"), "content") as object[]; if (parts == null) continue;
                    before = parts.OfType<Dict>().Any(p => Json.Str(p, "type") == "tool_use") ? null : Json.Str(d, "uuid");
                    // As in the live chat: the opening line and the answer, not the notes in between.
                    foreach (Dict p in parts.OfType<Dict>())
                    {
                        string t = Json.Str(p, "text").Trim();
                        if (Json.Str(p, "type") == "tool_use") { tools = true; answer = null; }
                        else if (Json.Str(p, "type") != "text" || t.Length == 0) continue;
                        else if (!tools) c.Lines.Add(new Said { Text = t });
                        else answer = answer == null ? t : answer + "\n\n" + t;
                    }
                }
            }
        }
        if (answer != null) c.Lines.Add(new Said { Text = answer });
        if (c.Title.Length == 0)
        {
            Said first = c.Lines.FirstOrDefault(l => l.ByUser);
            c.Title = first == null ? "" : Short(first.Text, 60);
        }
        return c;
    }

    static List<string> FilesIn(string s)
    {
        int at = s.IndexOf(HouseWindow.FilesMark, StringComparison.Ordinal);
        return at < 0 ? null : s.Substring(at + HouseWindow.FilesMark.Length).Split('\n').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
    }

    static bool True(Dict d, string k) { return Json.Get(d, k) as bool? == true; }

    static string Words(object content)
    {
        object[] parts = content as object[];
        return parts == null ? content as string ?? "" : string.Join("\n", parts.OfType<Dict>().Where(p => Json.Str(p, "type") == "text").Select(p => Json.Str(p, "text")));
    }

    // What the user really typed or said, without the marks the app and engine add.
    static string Clean(string s)
    {
        s = Regex.Replace(s, @"<system-reminder>[\s\S]*?</system-reminder>", "").Trim();
        if (s.StartsWith("<") || s.StartsWith("[Request interrupted")) return "";
        s = Regex.Replace(s, @"^(\[(spoken|order 66|scheduled)\] )+", "");
        int at = s.IndexOf(HouseWindow.FilesMark, StringComparison.Ordinal);
        if (at >= 0) s = s.Substring(0, at) + "\n\nAttached: " + string.Join(", ", s.Substring(at + HouseWindow.FilesMark.Length).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Substring(p.LastIndexOf('\\') + 1).Trim()));
        return s.Trim();
    }

    public static string Short(string s, int most) { s = Regex.Replace(s, @"\s+", " ").Trim(); return s.Length <= most ? s : s.Substring(0, most).TrimEnd() + "..."; }
}

partial class HouseWindow
{
    // ---- showing what was said before ----

    void ShowPast()
    {
        string id; try { id = File.ReadAllText(sessionFile).Trim(); } catch { return; }
        Engine e = engine;
        ThreadPool.QueueUserWorkItem(delegate
        {
            List<Said> lines; try { lines = PastChat.Load(Path.Combine(PastChat.Folder, id + ".jsonl")).Lines; } catch { return; }
            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (engine != e || lines.Count == 0) return;
                InsertPast(lines, lines.Count);
                Dispatcher.BeginInvoke(new Action(chatScroll.ScrollToEnd), DispatcherPriority.Loaded);
            }));
        });
    }

    // Puts up to 30 earlier messages at the top, with a button for the ones before that.
    void InsertPast(List<Said> lines, int end)
    {
        int from = Math.Max(0, end - 30), at = 0;
        if (from > 0)
        {
            Button more = MakeButton("Show earlier messages", Brushes.Transparent, Green, "Earlier"); more.HorizontalAlignment = HorizontalAlignment.Center;
            more.Click += delegate
            {
                double was = chatScroll.ExtentHeight, y = chatScroll.VerticalOffset;
                chatList.Children.Remove(more); InsertPast(lines, from); chatScroll.UpdateLayout();
                chatScroll.ScrollToVerticalOffset(y + chatScroll.ExtentHeight - was);
            };
            chatList.Children.Insert(at++, more);
        }
        for (int i = from; i < end; i++)
        {
            if (lines[i].ByUser) { chatList.Children.Insert(at++, UserBubble(lines[i].Text)); continue; }
            Bubble b = NewBubble(); FillBubble(b, lines[i].Text); chatList.Children.Insert(at++, b.Frame);
        }
    }

    // ---- files and pictures handed over ----

    public const string FilesMark = "\n\n[Attached files]\n";
    readonly List<string> attached = new List<string>(); List<string> carry, lastFiles; WrapPanel tray;
    static bool IsPicture(string f) { return Regex.IsMatch(f, @"\.(png|jpe?g|gif|webp)$", RegexOptions.IgnoreCase); }

    void AddFiles(IEnumerable<string> files)
    {
        foreach (string f in files) if (!attached.Contains(f, StringComparer.OrdinalIgnoreCase) && (File.Exists(f) || Directory.Exists(f))) attached.Add(f);
        FillTray(); box.Focus();
    }

    void FillTray()
    {
        tray.Children.Clear(); tray.Visibility = attached.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (string file in attached)
        {
            string f = file; StackPanel p = new StackPanel { Orientation = Orientation.Horizontal };
            Image small = IsPicture(f) ? Thumb(f, 34) : null;
            if (small != null) { small.Margin = new Thickness(0, 0, 8, 0); p.Children.Add(small); }
            p.Children.Add(new TextBlock { Text = PastChat.Short(Path.GetFileName(f.TrimEnd('\\')), 34), VerticalAlignment = VerticalAlignment.Center, FontSize = 13 });
            p.Children.Add(new TextBlock { Text = "\uE711", FontFamily = Icons, FontSize = 9, Foreground = Faint, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 1, 0, 0) });
            Button b = MakeButton(p, Mono, Ink, "Attached", 12); b.Margin = new Thickness(0, 0, 6, 4); b.Padding = new Thickness(8, 4, 8, 4); b.ToolTip = f + "\nClick to take it off";
            AutomationProperties.SetName(b, "Remove " + Path.GetFileName(f)); b.Click += delegate { attached.Remove(f); FillTray(); };
            tray.Children.Add(b);
        }
    }

    static Image Thumb(string file, int height)
    {
        try
        {
            BitmapImage i = new BitmapImage(); i.BeginInit(); i.CacheOption = BitmapCacheOption.OnLoad; i.DecodePixelHeight = height * 2; i.UriSource = new Uri(file); i.EndInit(); i.Freeze();
            return new Image { Source = i, Height = height, Stretch = Stretch.Uniform };
        }
        catch { return null; }
    }

    void PickFiles()
    {
        Microsoft.Win32.OpenFileDialog d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Give Icarus some files" };
        if (d.ShowDialog(this) == true) AddFiles(d.FileNames);
    }

    // Ctrl+V with a screenshot or copied files. Words are left to paste as usual.
    bool PasteFiles()
    {
        try
        {
            if (Clipboard.ContainsFileDropList()) { AddFiles(Clipboard.GetFileDropList().Cast<string>().ToArray()); return true; }
            if (Clipboard.ContainsText() || !Clipboard.ContainsImage()) return false;
            string dir = Path.Combine(Path.GetTempPath(), "J"); Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "pasted-" + DateTime.Now.ToString("HHmmss-fff") + ".png");
            PngBitmapEncoder png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(Clipboard.GetImage()));
            using (FileStream f = File.Create(file)) png.Save(f);
            AddFiles(new[] { file }); return true;
        }
        catch (Exception x) { Note("I couldn't paste that: " + x.Message); return true; }
    }

    void WatchDrops(UIElement on)
    {
        on.AllowDrop = true;
        on.PreviewDragOver += delegate(object s, DragEventArgs e) { if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effects = DragDropEffects.Copy; e.Handled = true; } };
        on.PreviewDrop += delegate(object s, DragEventArgs e) { string[] f = e.Data.GetData(DataFormats.FileDrop) as string[]; if (f != null) { AddFiles(f); e.Handled = true; } };
    }

    void ShowFiles(List<string> files)
    {
        foreach (string f in files)
        {
            Image i = IsPicture(f) ? Thumb(f, 130) : null; FrameworkElement e;
            if (i != null) e = new Border { Child = i, BorderBrush = Line, BorderThickness = new Thickness(1), Padding = new Thickness(3), Background = Card };
            else e = new Border { Child = new TextBlock { Text = Path.GetFileName(f.TrimEnd('\\')), Foreground = Ink, FontSize = 13 }, Background = Mono, CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 6, 12, 7) };
            e.HorizontalAlignment = HorizontalAlignment.Right; e.Margin = new Thickness(60, 0, 6, 6); e.Tag = "Attached: " + Path.GetFileName(f); e.ToolTip = f; AddChat(e);
        }
        chatScroll.ScrollToEnd();
    }

    // Ordinary-sized pictures go along with the message, so Icarus sees them at once. Everything else is opened from where it is.
    static object WithFiles(string text, List<string> files)
    {
        if (files == null || files.Count == 0) return text;
        List<object> parts = new List<object>();
        foreach (string f in files.Where(IsPicture))
            try
            {
                if (new FileInfo(f).Length > 3500000) continue;
                string kind = Path.GetExtension(f).TrimStart('.').ToLowerInvariant();
                parts.Add(new Dict { { "type", "image" }, { "source", new Dict { { "type", "base64" }, { "media_type", "image/" + (kind == "jpg" ? "jpeg" : kind) }, { "data", Convert.ToBase64String(File.ReadAllBytes(f)) } } } });
            }
            catch { }
        text += FilesMark + string.Join("\n", files);
        if (parts.Count == 0) return text;
        parts.Add(new Dict { { "type", "text" }, { "text", text } });
        return parts.ToArray();
    }

    // ---- copying a reply ----

    static Button CopyButton(Border frame)
    {
        Button b = IconButton("\uE8C8", Brushes.Transparent, Faint, "Copy", "Copy this reply"); b.Width = b.Height = 28; b.FontSize = 13; b.Focusable = false;
        b.HorizontalAlignment = HorizontalAlignment.Right; b.VerticalAlignment = VerticalAlignment.Top; b.Margin = new Thickness(0, -2, -36, 0); b.Opacity = 0;
        frame.MouseEnter += delegate { b.Opacity = 1; }; frame.MouseLeave += delegate { b.Opacity = 0; };
        b.Click += delegate
        {
            try { Clipboard.SetText(frame.Tag as string ?? ""); } catch { return; }
            b.Content = "\uE73E"; DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            t.Tick += delegate { t.Stop(); b.Content = "\uE8C8"; }; t.Start();
        };
        return b;
    }
}
