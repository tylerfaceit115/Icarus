// What the user can choose under the message box (model, thinking, connectors, project), and going back to an earlier message.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Dict = System.Collections.Generic.Dictionary<string, object>;
using Path = System.IO.Path;

partial class HouseWindow
{
    static Dict ReadStore(string file) { try { return File.Exists(file) ? Json.Read(File.ReadAllText(file)) ?? new Dict() : new Dict(); } catch { return new Dict(); } }
    void SaveStore(string file, object d) { try { File.WriteAllText(file, Json.Write(d)); } catch (Exception x) { Note("I couldn't save that: " + x.Message); } }

    // ---- a small menu in the app's own colours ----

    class Pick { public string Text, Tip; public bool On; public Action Do; } // no action: a heading

    static void ShowMenu(Button at, IEnumerable<Pick> items)
    {
        StackPanel list = new StackPanel { MinWidth = 190 };
        Popup p = new Popup { PlacementTarget = at, Placement = PlacementMode.Top, StaysOpen = false, AllowsTransparency = true, VerticalOffset = -4 };
        foreach (Pick item in items)
        {
            Pick i = item;
            if (i.Do == null) { list.Children.Add(new TextBlock { Text = i.Text, Foreground = Faint, FontSize = 12, Margin = new Thickness(12, 8, 12, 2) }); continue; }
            DockPanel row = new DockPanel();
            TextBlock tick = new TextBlock { Text = i.On ? "\uE73E" : "", FontFamily = Icons, FontSize = 11, Width = 20, Foreground = Green, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(tick, Dock.Left); row.Children.Add(tick);
            StackPanel words = new StackPanel(); words.Children.Add(new TextBlock { Text = i.Text });
            if (i.Tip != null) words.Children.Add(new TextBlock { Text = i.Tip, Foreground = Faint, FontSize = 12 });
            row.Children.Add(words);
            Button b = MakeButton(row, Brushes.Transparent, Ink, "MenuItem", 8); b.HorizontalContentAlignment = HorizontalAlignment.Stretch; b.Padding = new Thickness(8, 5, 12, 5);
            AutomationProperties.SetName(b, i.Text + (i.On ? ", chosen" : "")); b.Click += delegate { p.IsOpen = false; i.Do(); };
            list.Children.Add(b);
        }
        ScrollViewer v = new ScrollViewer { Content = list, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        p.Child = new Border { Child = v, Background = Card, BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(5) };
        TextElement.SetFontFamily(p.Child, new FontFamily("Segoe UI Variable Text, Segoe UI")); TextElement.SetFontSize(p.Child, 13.5);
        p.IsOpen = true;
    }

    // ---- model, thinking and connectors ----

    Button modelButton, projectButton; bool restartLater; string goBack;
    string ChoicesFile { get { return Path.Combine(house, "choices.txt"); } }
    static readonly string[][] Models = { new[] { "opus", "Opus", "The cleverest, and what I normally use" }, new[] { "sonnet", "Sonnet", "Lighter, and still very capable" }, new[] { "haiku", "Haiku", "For quick, simple things" } };
    static readonly string[][] Efforts = { new[] { "", "Standard", null }, new[] { "low", "Low", null }, new[] { "medium", "Medium", null }, new[] { "high", "High", null }, new[] { "max", "Max", "Slowest, for really hard problems" } };

    // Only ever a value from the lists above, whatever the file says.
    string Chosen(string key, string[][] from) { string v = Json.Str(ReadStore(ChoicesFile), key); return from.Any(m => m[0] == v) ? v : from[0][0]; }
    bool Connectors { get { return Json.Str(ReadStore(ChoicesFile), "connectors") == "on"; } }

    void Choose(string key, string value) { Dict d = ReadStore(ChoicesFile); d[key] = value; SaveStore(ChoicesFile, d); ShowChoices(); Restart(); }

    string ExtraArgs(bool resuming)
    {
        string s = " --model " + Chosen("model", Models), effort = Chosen("effort", Efforts); Guid g;
        if (effort.Length > 0) s += " --effort " + effort;
        // Leaving out claude.ai connectors makes replies start about 0.2 s sooner (src\tests\start-speed.ps1).
        if (!Connectors) s += " --strict-mcp-config";
        if (resuming && Guid.TryParse(goBack, out g)) s += " --resume-session-at " + g + " --fork-session";
        goBack = null;
        return s;
    }

    void BuildChoices(Panel into)
    {
        StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 10, 6) };
        projectButton = MakeButton("", Brushes.Transparent, Faint, "Project", 8); modelButton = MakeButton("", Brushes.Transparent, Faint, "Model", 8);
        foreach (Button b in new[] { projectButton, modelButton }) { b.FontSize = 12.5; b.Padding = new Thickness(6, 2, 6, 3); row.Children.Add(b); }
        projectButton.ToolTip = "Projects keep their own instructions and files"; modelButton.ToolTip = "Which Claude model I use, and how hard I think";
        projectButton.Click += delegate { ProjectMenu(); };
        modelButton.Click += delegate
        {
            string model = Chosen("model", Models), effort = Chosen("effort", Efforts); List<Pick> all = new List<Pick> { new Pick { Text = "Model" } };
            foreach (string[] m in Models) { string id = m[0]; all.Add(new Pick { Text = m[1], Tip = m[2], On = id == model, Do = delegate { Choose("model", id); } }); }
            all.Add(new Pick { Text = "Thinking" });
            foreach (string[] m in Efforts) { string id = m[0]; all.Add(new Pick { Text = m[1], Tip = m[2], On = id == effort, Do = delegate { Choose("effort", id); } }); }
            all.Add(new Pick { Text = "Extras" });
            all.Add(new Pick { Text = "Online connectors", Tip = "Google Drive and others from your Claude account", On = Connectors, Do = delegate { Choose("connectors", Connectors ? "off" : "on"); } });
            ShowMenu(modelButton, all);
        };
        into.Children.Add(row); ShowChoices();
    }

    void ShowChoices()
    {
        string effort = Chosen("effort", Efforts);
        modelButton.Content = Models.First(m => m[0] == Chosen("model", Models))[1] + (effort.Length > 0 ? ", " + Efforts.First(m => m[0] == effort)[1].ToLowerInvariant() + " thinking" : "") + " \u25BE";
        projectButton.Content = (project.Length > 0 ? PastChat.Short(project, 26) : "No project") + " \u25BE";
        projectButton.Foreground = project.Length > 0 ? Green : Faint;
    }

    // Starts the engine again on the same chat, so a new choice takes effect. Waits for a job to finish first.
    void Restart()
    {
        if (busy) { restartLater = true; Small("That starts once I've finished this"); return; }
        restartLater = false;
        if (engine != null) { engine.Stop(); engine = null; }
        StartEngine(true);
    }

    // ---- projects: instructions and files to work with, switched on and off in the one chat ----

    string project = "";
    string ProjectsFile { get { return Path.Combine(house, "projects.txt"); } }
    string ChatProjectsFile { get { return Path.Combine(house, "chat-projects.txt"); } }
    string ThisChat { get { try { return File.Exists(sessionFile) ? File.ReadAllText(sessionFile).Trim() : ""; } catch { return ""; } } }

    void RememberProject(string id)
    {
        if (id.Length == 0) return;
        Dict d = ReadStore(ChatProjectsFile); if (Json.Str(d, id) == project) return;
        if (project.Length > 0) d[id] = project; else d.Remove(id);
        SaveStore(ChatProjectsFile, d);
    }

    void SetProject(string name) { project = name; RememberProject(ThisChat); ShowChoices(); Restart(); }

    // The instructions to start with: about-j.md, plus the project's own when there is one.
    string PromptFile()
    {
        string about = Path.Combine(house, "about-j.md"); Dict p = project.Length > 0 ? Json.Obj(ReadStore(ProjectsFile), project) : null;
        if (p == null) return about;
        try
        {
            object[] files = Json.Get(p, "files") as object[] ?? new object[0]; string file = Path.Combine(house, "prompt-in-use.txt");
            StringBuilder s = new StringBuilder(File.ReadAllText(about)).Append("\n\n## This project: " + project + "\n\nThe user has switched on a project they set up. Follow its instructions below; the house rules still come first.\n\n" + Json.Str(p, "instructions") + "\n");
            if (files.Length > 0) s.Append("\nThe project's files. Open them when they'd help:\n" + string.Join("\n", files.Select(f => "- " + f)) + "\n");
            File.WriteAllText(file, s.ToString(), new UTF8Encoding(false)); return file;
        }
        catch { return about; }
    }

    void ProjectMenu()
    {
        List<Pick> all = new List<Pick> { new Pick { Text = "We're working on" }, new Pick { Text = "No project", On = project.Length == 0, Do = delegate { SetProject(""); } } };
        foreach (string name in ReadStore(ProjectsFile).Keys.OrderBy(k => k)) { string n = name; all.Add(new Pick { Text = n, On = n == project, Do = delegate { SetProject(n); } }); }
        all.Add(new Pick { Text = "Set up" }); all.Add(new Pick { Text = "New project...", Do = delegate { EditProject(""); } });
        if (project.Length > 0) all.Add(new Pick { Text = "Change this project...", Do = delegate { EditProject(project); } });
        ShowMenu(projectButton, all);
    }

    static TextBox Field(string name, string text, double height)
    {
        TextBox t = new TextBox { Text = text, Background = Card, Foreground = Ink, CaretBrush = Ink, BorderBrush = Line, Padding = new Thickness(8, 7, 8, 7), Margin = new Thickness(0, 4, 0, 12), TextWrapping = TextWrapping.Wrap };
        if (height > 0) { t.Height = height; t.AcceptsReturn = true; t.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; }
        AutomationProperties.SetName(t, name); return t;
    }

    void EditProject(string old)
    {
        Dict p = Json.Obj(ReadStore(ProjectsFile), old) ?? new Dict();
        List<string> files = (Json.Get(p, "files") as object[] ?? new object[0]).OfType<string>().ToList();
        StackPanel all = new StackPanel { Margin = new Thickness(18) }; TextElement.SetForeground(all, Ink);
        Window w = new Window { Title = old.Length > 0 ? "Change project" : "New project", Owner = IsLoaded ? this : null, Width = 460, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Paper, Content = all, FontFamily = FontFamily, FontSize = 14, Resources = Resources };
        TextBox name = Field("Name", old, 0), told = Field("Instructions", Json.Str(p, "instructions"), 140); WrapPanel list = new WrapPanel { Margin = new Thickness(0, 4, 0, 6) };
        Action fill = null;
        fill = delegate
        {
            list.Children.Clear();
            foreach (string file in files) { string f = file; Button b = MakeButton(PastChat.Short(Path.GetFileName(f), 32) + "  \u00D7", Mono, Ink, "ProjectFile", 10); b.ToolTip = f + "\nClick to take it out"; b.Margin = new Thickness(0, 0, 6, 6); b.Click += delegate { files.Remove(f); fill(); }; list.Children.Add(b); }
        };
        fill();
        Button add = MakeButton("Add files...", Mono, Green, "AddProjectFiles", 14), save = MakeButton("Save", Fill, Brushes.White, "SaveProject", 16), drop = MakeButton("Remove project", Brushes.Transparent, Coral, "RemoveProject", 16);
        add.HorizontalAlignment = HorizontalAlignment.Left; save.Padding = new Thickness(18, 7, 18, 8);
        add.Click += delegate { Microsoft.Win32.OpenFileDialog d = new Microsoft.Win32.OpenFileDialog { Multiselect = true }; if (d.ShowDialog(w) == true) { files.AddRange(d.FileNames.Where(f => !files.Contains(f))); fill(); } };
        TextBlock wrong = new TextBlock { Foreground = Coral, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        save.Click += delegate
        {
            string n = Regex.Replace(name.Text, @"\s+", " ").Trim(); Dict store = ReadStore(ProjectsFile);
            if (n.Length == 0) { wrong.Text = "It needs a name."; return; }
            if (n != old && store.ContainsKey(n)) { wrong.Text = "You already have a project called that."; return; }
            if (old.Length > 0 && n != old)
            {
                store.Remove(old); Dict chats = ReadStore(ChatProjectsFile);
                foreach (string id in chats.Keys.Where(k => Json.Str(chats, k) == old).ToArray()) chats[id] = n;
                SaveStore(ChatProjectsFile, chats);
            }
            store[n] = new Dict { { "instructions", told.Text.Trim() }, { "files", files.ToArray() } }; SaveStore(ProjectsFile, store); w.Close(); SetProject(n);
        };
        drop.ToolTip = "The files themselves are kept";
        drop.Click += delegate { Dict store = ReadStore(ProjectsFile); store.Remove(old); SaveStore(ProjectsFile, store); w.Close(); SetProject(""); };
        all.Children.Add(new TextBlock { Text = "Name" }); all.Children.Add(name);
        all.Children.Add(new TextBlock { Text = "What should I always know or do in this project?", TextWrapping = TextWrapping.Wrap }); all.Children.Add(told);
        all.Children.Add(new TextBlock { Text = "Files I should have to hand" }); all.Children.Add(list); all.Children.Add(add); all.Children.Add(wrong);
        DockPanel end = new DockPanel { Margin = new Thickness(0, 14, 0, 0), LastChildFill = false }; DockPanel.SetDock(save, Dock.Right); end.Children.Add(save);
        if (old.Length > 0) { DockPanel.SetDock(drop, Dock.Left); end.Children.Add(drop); }
        all.Children.Add(end); name.Focus(); w.ShowDialog();
    }

    // ---- going back: change a message, or ask it again ----

    Border editing; DockPanel editBar;

    void BuildEditBar(Panel into)
    {
        editBar = new DockPanel { Margin = new Thickness(16, 8, 10, 0), Visibility = Visibility.Collapsed };
        Button x = MakeButton("Cancel", Brushes.Transparent, Green, "CancelEdit", 8); x.Padding = new Thickness(6, 1, 6, 2); x.FontSize = 12.5; x.Click += delegate { EndEdit(); box.Clear(); };
        DockPanel.SetDock(x, Dock.Right); editBar.Children.Add(x);
        editBar.Children.Add(new TextBlock { Text = "Changing an earlier message. We'll carry on from there.", Foreground = Faint, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        into.Children.Add(editBar);
    }

    void EndEdit() { editing = null; editBar.Visibility = Visibility.Collapsed; }

    void AddBubbleButtons(Border frame, Grid inside)
    {
        StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-72, -3, 0, 0), Opacity = 0 };
        Button edit = IconButton("\uE70F", Brushes.Transparent, Faint, "Edit", "Change this and carry on from here. Things I've already done on your PC aren't undone."), again = IconButton("\uE72C", Brushes.Transparent, Faint, "Again", "Ask this again. Things I've already done on your PC aren't undone.");
        foreach (Button b in new[] { edit, again }) { b.Width = b.Height = 28; b.FontSize = 13; b.Focusable = false; row.Children.Add(b); }
        edit.Click += delegate { editing = frame; editBar.Visibility = Visibility.Visible; box.Text = WordsOf(frame); box.CaretIndex = box.Text.Length; box.Focus(); };
        again.Click += delegate { EndEdit(); if (GoBack(frame)) SendText(WordsOf(frame)); };
        frame.MouseEnter += delegate { row.Opacity = 1; }; frame.MouseLeave += delegate { row.Opacity = 0; };
        inside.Children.Add(row);
    }

    static string WordsOf(Border b) { string t = b.Tag as string ?? ""; int at = t.IndexOf("\n\nAttached: ", StringComparison.Ordinal); return at < 0 ? t : t.Substring(0, at); }

    // Which saved message a bubble stands for: the same words, counting back from the end in case they were said more than once.
    static Said FindSaid(List<Said> lines, string words, int later)
    {
        List<Said> same = lines.Where(l => l.ByUser && (l.Text == words || l.Text.StartsWith(words + "\n\nAttached: "))).ToList();
        return same.Count > later ? same[same.Count - 1 - later] : null;
    }

    // Rewinds the chat to just before a message. The chat as it was is kept on disk, out of sight.
    bool GoBack(Border frame)
    {
        if (busy) { Small("Let me finish, or press Stop first"); return false; }
        int at = chatList.Children.IndexOf(frame); string words = WordsOf(frame); if (at < 0) return false;
        Said said = null;
        try { said = FindSaid(PastChat.Load(Path.Combine(PastChat.Folder, ThisChat + ".jsonl")).Lines, words, chatList.Children.OfType<Border>().Count(b => chatList.Children.IndexOf(b) > at && b.Background == Mine && WordsOf(b) == words)); } catch { }
        if (said == null || said.Before == null) { Small("I can't go back to that one. It's too far back, or it came in the middle of a job."); return false; }
        while (chatList.Children.Count > at) chatList.Children.RemoveAt(at);
        if (ChatEmpty) chatList.Children.Add(new TextBlock { Tag = "", Height = 4 }); // so the welcome doesn't bring back what was just taken out
        chips = null; live = null; liveText = "";
        if (engine != null) { engine.Stop(); engine = null; }
        if (said.Files != null) { attached.Clear(); attached.AddRange(said.Files.Where(f => File.Exists(f) || Directory.Exists(f))); FillTray(); }
        if (said.Before.Length == 0) { try { File.Delete(sessionFile); } catch { } StartEngine(false); }
        else { goBack = said.Before; StartEngine(true); }
        return engine != null;
    }
}
