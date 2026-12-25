// How Icarus looks: colours, light and dark mode, chat bubbles, the activity list and the permission box.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;

class Bubble { public Border Frame; public RichTextBox Text; }

partial class HouseWindow
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int what, ref int value, int size);

    // ---- colours: these brushes are shared, so changing their colour repaints the whole window at once ----

    static SolidColorBrush S(string hex) { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
    static Brush Fixed(string hex) { Brush b = S(hex); b.Freeze(); return b; }
    static readonly SolidColorBrush Ink = S("#1B2722"), Faint = S("#5F7068"), Paper = S("#EFF4F1"), Card = S("#FFFFFF"),
        Green = S("#2A654F"), Coral = S("#C43F25"), Line = S("#D8E2DC"), Mono = S("#E0E9E4"), Side = S("#E2EBE6"), Mine = S("#D3E7DC"), Dot = S("#5BC79A");
    static readonly Brush Fill = Fixed("#2F6F58"), Hot = Fixed("#D0452A");
    static readonly SolidColorBrush[] Shades = { Ink, Faint, Paper, Card, Green, Coral, Line, Mono, Side, Mine };
    static readonly string[] Light = { "#1B2722", "#56675F", "#F6F9F7", "#FFFFFF", "#2A654F", "#C43F25", "#D8E2DC", "#E6EEE9", "#E2EBE6", "#D3E7DC" };
    static readonly string[] Dark = { "#E4EDE8", "#95A89F", "#141B18", "#1E2824", "#7FD0AE", "#FF8D73", "#2D3A34", "#26312C", "#0E1412", "#24453A" };
    static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Big = new FontFamily("Segoe UI Variable Display, Segoe UI"), Code = new FontFamily("Consolas");

    bool dark; Button themeButton;
    string ThemeFile { get { return Path.Combine(house, "theme.txt"); } }

    static bool WindowsIsDark()
    {
        try { return (int)Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) == 0; }
        catch { return false; }
    }

    void SetTheme(bool on)
    {
        dark = on;
        for (int i = 0; i < Shades.Length; i++) Shades[i].Color = (Color)ColorConverter.ConvertFromString(on ? Dark[i] : Light[i]);
        themeButton.Content = on ? "\uE706" : "\uE708"; themeButton.ToolTip = on ? "Switch to light mode" : "Switch to dark mode";
        AutomationProperties.SetName(themeButton, (string)themeButton.ToolTip);
        IntPtr h = new WindowInteropHelper(this).Handle; int v = on ? 1 : 0;
        if (h != IntPtr.Zero) try { DwmSetWindowAttribute(h, 20, ref v, 4); } catch { }
    }

    // ---- building blocks ----

    static Button MakeButton(object content, Brush back, Brush fore, string id, double radius = 8)
    {
        FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border)) { Name = "b" };
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        border.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
        FrameworkElementFactory cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
        cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(cp);
        ControlTemplate t = new ControlTemplate(typeof(Button)) { VisualTree = border };
        Trigger hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        if (back == Brushes.Transparent) hover.Setters.Add(new Setter(Border.BackgroundProperty, Fixed("#24809088"), "b"));
        else hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.85));
        Trigger focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BorderBrushProperty, Fixed("#E8B84A"), "b"));
        Trigger off = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        off.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45));
        t.Triggers.Add(hover); t.Triggers.Add(focus); t.Triggers.Add(off);
        Button b = new Button { Content = content, Background = back, Foreground = fore, Padding = new Thickness(12, 6, 12, 6), Template = t, Cursor = Cursors.Hand, FocusVisualStyle = null };
        AutomationProperties.SetAutomationId(b, id);
        return b;
    }

    static Button IconButton(string glyph, Brush back, Brush fore, string id, string tip)
    {
        Button b = MakeButton(glyph, back, fore, id, 20);
        b.FontFamily = Icons; b.FontSize = 15; b.Width = b.Height = 38; b.Padding = new Thickness(0); b.ToolTip = tip;
        AutomationProperties.SetName(b, tip);
        return b;
    }

    static readonly string Styles = @"<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
<Style TargetType='ScrollBar'><Setter Property='Width' Value='10'/><Setter Property='MinWidth' Value='10'/><Setter Property='Background' Value='Transparent'/>
<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'><Grid Background='Transparent'><Track x:Name='PART_Track' IsDirectionReversed='True'>
<Track.DecreaseRepeatButton><RepeatButton Command='ScrollBar.PageUpCommand' Opacity='0' Focusable='False'/></Track.DecreaseRepeatButton>
<Track.IncreaseRepeatButton><RepeatButton Command='ScrollBar.PageDownCommand' Opacity='0' Focusable='False'/></Track.IncreaseRepeatButton>
<Track.Thumb><Thumb MinHeight='30'><Thumb.Template><ControlTemplate TargetType='Thumb'><Border x:Name='t' Margin='2,2' CornerRadius='3' Background='#70809088'/>
<ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='t' Property='Background' Value='#B0809088'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
</Track></Grid></ControlTemplate></Setter.Value></Setter></Style>
<Style TargetType='TextBox'><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='TextBox'><Border CornerRadius='10' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}'>
<ScrollViewer x:Name='PART_ContentHost' Focusable='False' HorizontalScrollBarVisibility='Hidden' VerticalScrollBarVisibility='Hidden'/></Border></ControlTemplate></Setter.Value></Setter></Style></ResourceDictionary>";

    // ---- layout ----

    ScrollViewer chatScroll, actScroll; StackPanel chatList, actList; Button chatTab, activityTab; int unseen;
    TextBlock hint, askWarn; Button askToggle; Panel chips;
    const double Column = 820; // words stay a comfortable width however far the window is stretched

    void Build()
    {
        Resources = (ResourceDictionary)XamlReader.Parse(Styles);
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        DockPanel root = new DockPanel { Background = Side };
        TextElement.SetForeground(root, Ink);

        BuildSide(); DockPanel.SetDock(side, Dock.Left); root.Children.Add(side);

        // The room runs edge to edge along the top, and the page overlaps its floor.
        Viewbox view = new Viewbox { Child = room, Stretch = Stretch.Uniform, Height = 150, VerticalAlignment = VerticalAlignment.Top }; // never zooms in, so the face stays in view
        Grid scene = new Grid { Height = 170, VerticalAlignment = VerticalAlignment.Top, ClipToBounds = true };
        scene.Children.Add(view); Border pill = BuildPill(); scene.Children.Add(pill);
        scene.SizeChanged += delegate { pill.MaxWidth = Math.Max(120, Math.Min(360, scene.ActualWidth - 28)); };
        DockPanel page = new DockPanel();
        Border sheet = new Border { Child = page, Background = Paper, CornerRadius = new CornerRadius(20, 20, 0, 0), Margin = new Thickness(0, 146, 0, 0), Padding = new Thickness(0, 8, 0, 0) };
        Grid right = new Grid(); right.Children.Add(scene); right.Children.Add(sheet); root.Children.Add(right);

        pageTitle = new TextBlock { FontFamily = Big, FontSize = 24, FontWeight = FontWeights.SemiBold };
        pageAbout = new TextBlock { Foreground = Faint, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        pageHead = new StackPanel { MaxWidth = Column, Margin = new Thickness(20, 8, 20, 12), Visibility = Visibility.Collapsed };
        pageHead.Children.Add(pageTitle); pageHead.Children.Add(pageAbout); DockPanel.SetDock(pageHead, Dock.Top); page.Children.Add(pageHead);
        // The message box, with talking and sending inside it.
        DockPanel entry = new DockPanel { Margin = new Thickness(6, 4, 5, 4) };
        send = IconButton("\uE74A", Fill, Brushes.White, "Send", "Send (Enter)");
        send.VerticalAlignment = VerticalAlignment.Bottom; send.Margin = new Thickness(6, 0, 0, 0); send.Click += delegate { SendBox(); };
        earsButton = IconButton("", Mono, Green, "Ears", ""); earsButton.VerticalAlignment = VerticalAlignment.Bottom; earsButton.Margin = new Thickness(6, 0, 0, 0); earsButton.Focusable = false;
        ShowEars(false); earsButton.Click += delegate { ToggleEars(); };
        stop = MakeButton("Stop", Brushes.Transparent, Coral, "Stop", 18);
        stop.ToolTip = "Stop what I'm doing now"; stop.Height = 38; stop.VerticalAlignment = VerticalAlignment.Bottom; stop.Visibility = Visibility.Collapsed;
        stop.Click += delegate { StopTurn(); holding = null; Hush(); };
        foreach (Button b in new[] { send, earsButton, stop }) { DockPanel.SetDock(b, Dock.Right); entry.Children.Add(b); }
        Button clip = IconButton("\uE723", Brushes.Transparent, Faint, "Attach", "Give me files or pictures. You can also drop them on me, or paste a screenshot.");
        clip.VerticalAlignment = VerticalAlignment.Bottom; clip.Click += delegate { PickFiles(); }; DockPanel.SetDock(clip, Dock.Left); entry.Children.Add(clip);
        box = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 38, MaxHeight = 150, Padding = new Thickness(8, 9, 4, 8), BorderThickness = new Thickness(0),
            Background = Brushes.Transparent, Foreground = Ink, CaretBrush = Ink, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetAutomationId(box, "Message"); AutomationProperties.SetName(box, "Message to Icarus");
        hint = new TextBlock { Text = "Type here, or say \u201CIcarus\u201D and talk", Foreground = Faint, IsHitTestVisible = false, Margin = new Thickness(11, 10, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        box.TextChanged += delegate { hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; };
        box.PreviewKeyDown += delegate(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0) { e.Handled = true; SendBox(); }
            else if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && PasteFiles()) e.Handled = true;
        };
        Grid writing = new Grid(); writing.Children.Add(hint); writing.Children.Add(box); entry.Children.Add(writing);
        tray = new WrapPanel { Margin = new Thickness(14, 9, 14, 0), Visibility = Visibility.Collapsed };
        StackPanel lower = new StackPanel(); BuildEditBar(lower); lower.Children.Add(tray); lower.Children.Add(entry); BuildChoices(lower); WatchDrops(this);
        Border composer = new Border { Child = lower, Background = Card, BorderBrush = Line, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(22) };
        box.GotKeyboardFocus += delegate { composer.BorderBrush = Green; }; box.LostKeyboardFocus += delegate { composer.BorderBrush = Line; };
        // The shadow sits on a plate behind, so the words in front stay sharp.
        Border shade = new Border { Background = Card, CornerRadius = new CornerRadius(22), Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 20, ShadowDepth = 3, Direction = 270, Opacity = 0.16 } };
        Grid lifted = new Grid { MaxWidth = Column, Margin = new Thickness(14, 6, 14, 14) }; lifted.Children.Add(shade); lifted.Children.Add(composer);
        DockPanel.SetDock(lifted, Dock.Bottom); page.Children.Add(lifted);

        BuildAsk(); DockPanel.SetDock(askCard, Dock.Bottom); page.Children.Add(askCard);

        chatList = new StackPanel { Margin = new Thickness(18, 8, 10, 10), MaxWidth = Column }; actList = new StackPanel { Margin = new Thickness(18, 0, 10, 10), MaxWidth = Column };
        chatScroll = Page(chatList, "Log", "Conversation"); actScroll = Page(actList, "ActivityLog", "Activity"); actScroll.Visibility = Visibility.Collapsed;
        BuildJobs(); BuildUsage(); BuildPlugins();
        Grid pages = new Grid(); pages.Children.Add(chatScroll); pages.Children.Add(actScroll); pages.Children.Add(jobsPage); pages.Children.Add(usagePage); pages.Children.Add(plugPage); page.Children.Add(pages);
        Content = root; ShowTab(false);

        string saved = ""; try { if (File.Exists(ThemeFile)) saved = File.ReadAllText(ThemeFile).Trim(); } catch { }
        SetTheme(saved.Length > 0 ? saved == "dark" : WindowsIsDark());
        SourceInitialized += delegate { SetTheme(dark); };
        talkTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        talkTimer.Tick += delegate { WatchTalking(); };
        Loaded += delegate { StartMouth(); if (!File.Exists(EarsOffFile)) StartEars(); talkTimer.Start(); };
        DispatcherTimer jobTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) }; jobTimer.Tick += delegate { WatchJobs(); }; Loaded += delegate { jobTimer.Start(); WatchVersion(); };
        Closing += delegate { talkTimer.Stop(); if (mouth != null) mouth.Stop(); StopEars(); HideBell(); };
    }

    static ScrollViewer Page(StackPanel list, string id, string name)
    {
        ScrollViewer v = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        AutomationProperties.SetAutomationId(v, id); AutomationProperties.SetName(v, name);
        // Bubbles would otherwise swallow the mouse wheel.
        v.PreviewMouseWheel += delegate(object s, MouseWheelEventArgs e) { v.ScrollToVerticalOffset(v.VerticalOffset - e.Delta * 0.7); e.Handled = true; };
        return v;
    }

    static bool AtEnd(ScrollViewer v) { return v.VerticalOffset + v.ViewportHeight >= v.ExtentHeight - 60; }

    void ShowTab(bool act) { ShowPage(act ? 1 : 0); }

    int pageNow;
    void OpenPage(int n) { ShowPage(n); if (n == 2) FillJobs(); if (n == 3) FillUsage(); if (n == 4) LoadPlugins(); }

    void ShowPage(int n)
    {
        FrameworkElement[] pages = { chatScroll, actScroll, jobsPage, usagePage, plugPage }; Button[] tabs = { chatTab, activityTab, jobsTab, usageTab, plugTab }; pageNow = n;
        for (int i = 0; i < pages.Length; i++)
        {
            pages[i].Visibility = i == n ? Visibility.Visible : Visibility.Collapsed;
            tabs[i].Background = i == n ? (Brush)Card : Brushes.Transparent; tabs[i].Foreground = i == n ? Green : Faint;
        }
        pageHead.Visibility = n == 0 ? Visibility.Collapsed : Visibility.Visible;
        pageTitle.Text = new[] { "", "Activity", "Jobs", "Usage", "Plug-ins" }[n];
        pageAbout.Text = new[] { "", "Everything I do behind the scenes. I never read this aloud.", "Things I do for you on a schedule.", "How much of your Claude plan is left.", "Extra skills and tools you can give me." }[n];
        if (n == 1) { unseen = 0; ShowUnseen(); }
        if (n < 2) ((ScrollViewer)pages[n]).ScrollToEnd();
    }

    // ---- the side: a slim strip of icons ----

    DockPanel side; StackPanel pageHead; TextBlock pageTitle, pageAbout;

    static Button NavButton(string glyph, string words, string id, string tip)
    {
        Grid icon = new Grid { VerticalAlignment = VerticalAlignment.Center };
        icon.Children.Add(new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 17, HorizontalAlignment = HorizontalAlignment.Center });
        icon.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = Coral, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(20, -2, 0, 0), Visibility = Visibility.Hidden });
        StackPanel p = new StackPanel(); p.Children.Add(icon); p.Children.Add(new TextBlock { Text = words, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) });
        Button b = MakeButton(p, Brushes.Transparent, Faint, id, 12); b.ToolTip = tip; b.Padding = new Thickness(0, 6, 0, 5); b.Margin = new Thickness(0, 0, 0, 4); AutomationProperties.SetName(b, words);
        return b;
    }

    void BuildSide()
    {
        chatTab = NavButton("\uE8BD", "Chat", "ChatTab", "Our conversation"); chatTab.Click += delegate { ShowTab(false); };
        activityTab = NavButton("\uE9D9", "Activity", "ActivityTab", "Everything I do behind the scenes"); activityTab.Click += delegate { ShowTab(true); };
        jobsTab = NavButton("\uE787", "Jobs", "JobsTab", "Things I do for you on a schedule"); jobsTab.Click += delegate { OpenPage(2); };
        usageTab = NavButton("\uE9D2", "Usage", "UsageTab", "How much of your Claude plan is left"); usageTab.Click += delegate { OpenPage(3); };
        plugTab = NavButton("\uEA86", "Plug-ins", "PluginsTab", "Extra skills and tools you can give me"); plugTab.Click += delegate { OpenPage(4); };
        StackPanel sideTop = new StackPanel(), sideEnd = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center }; foreach (Button b in new[] { chatTab, activityTab, jobsTab, usageTab, plugTab }) sideTop.Children.Add(b);

        themeButton = IconButton("", Brushes.Transparent, Green, "Theme", "");
        themeButton.Click += delegate { SetTheme(!dark); try { File.WriteAllText(ThemeFile, dark ? "dark" : "light"); } catch { } };
        speak = !File.Exists(VoiceOffFile);
        voiceButton = IconButton("", Brushes.Transparent, Green, "Voice", ""); ShowVoice(); voiceButton.Click += delegate { ToggleVoice(); };
        sideEnd.Children.Add(voiceButton); sideEnd.Children.Add(themeButton);

        side = new DockPanel { Width = 56, Margin = new Thickness(6, 14, 6, 10), LastChildFill = false }; DockPanel.SetDock(sideTop, Dock.Top); DockPanel.SetDock(sideEnd, Dock.Bottom);
        side.Children.Add(sideTop); side.Children.Add(sideEnd);
    }
    void ShowUnseen() { ((Grid)((StackPanel)activityTab.Content).Children[0]).Children[1].Visibility = unseen > 0 ? Visibility.Visible : Visibility.Hidden; }

    // ---- the status pill: what Icarus is doing, and roughly how far along it is ----

    TextBlock percent; Border track; readonly ScaleTransform filled = new ScaleTransform(0, 1); int reported = -1, steps;

    Border BuildPill()
    {
        status = new TextBlock { Foreground = Brushes.White, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        AutomationProperties.SetAutomationId(status, "Status"); AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        Ellipse dot = new Ellipse { Width = 8, Height = 8, Fill = Dot, Margin = new Thickness(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        percent = new TextBlock { Foreground = Fixed("#F6D27A"), FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(percent, "Percent");
        DockPanel says = new DockPanel(); DockPanel.SetDock(dot, Dock.Left); DockPanel.SetDock(percent, Dock.Right); says.Children.Add(dot); says.Children.Add(percent); says.Children.Add(status);
        Border bar = new Border { Background = Fixed("#F0C04E"), CornerRadius = new CornerRadius(1.5), RenderTransform = filled };
        track = new Border { Child = bar, Height = 3, Background = Fixed("#38FFFFFF"), CornerRadius = new CornerRadius(1.5), Margin = new Thickness(0, 4, 0, 1), MinWidth = 150 };
        StackPanel both = new StackPanel(); both.Children.Add(says); both.Children.Add(track); Meter();
        return new Border { Child = both, Background = Fixed("#E6131C18"), CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 5, 14, 6), Margin = new Thickness(14, 0, 14, 30),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, ToolTip = "The percentage is my best guess at how far along I am.\nCtrl+Alt+J calls me from anywhere." };
    }

    // Icarus says how far along it is by putting [40%] in a working note. Between those, and if it never does,
    // each step moves the figure on a little less than the one before, so it never claims to be finished early.
    void Meter()
    {
        if (!busy || reported < 0 && steps == 0) { ShowPercent(-1); return; }
        int from = Math.Max(0, reported);
        ShowPercent(Math.Min(99, Math.Max(from, (int)Math.Round(from + (95 - from) * (1 - Math.Exp(-steps / (reported < 0 ? 9.0 : 20.0)))))));
    }

    void ShowPercent(int n)
    {
        percent.Visibility = track.Visibility = n < 0 ? Visibility.Collapsed : Visibility.Visible; percent.Text = n < 0 ? "" : n + "%";
        double to = Math.Max(0, n) / 100.0;
        if (n > 0 && IsLoaded && SystemParameters.ClientAreaAnimation) filled.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(450)) { EasingFunction = new QuadraticEase() });
        else { filled.BeginAnimation(ScaleTransform.ScaleXProperty, null); filled.ScaleX = to; }
    }

    void FinishMeter()
    {
        if (reported < 0 && steps == 0) return;
        ShowPercent(100); DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) }; t.Tick += delegate { t.Stop(); Meter(); }; t.Start();
    }

    static readonly Regex Mark = new Regex(@"[ \t]*\[(\d{1,3})%\][ \t]*");
    static string Unmark(string t) { return Mark.Replace(t, " ").Trim(); }
    string TakeProgress(string t)
    {
        Match m = Mark.Match(t); if (!m.Success) return t;
        reported = Math.Min(99, int.Parse(m.Groups[1].Value)); steps = 0; Meter(); return Unmark(t);
    }
    // ---- the permission box ----

    void BuildAsk()
    {
        StackPanel ask = new StackPanel();
        ask.Children.Add(new TextBlock { Text = "Can I do this?", Foreground = Coral, FontWeight = FontWeights.SemiBold, FontSize = 13 });
        askTitle = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 16, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
        AutomationProperties.SetAutomationId(askTitle, "AskTitle");
        askWarn = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0), Foreground = Coral };
        askToggle = MakeButton("Show exactly what I'll run", Brushes.Transparent, Green, "AskToggle");
        askToggle.HorizontalAlignment = HorizontalAlignment.Left; askToggle.Padding = new Thickness(6, 3, 6, 3); askToggle.Margin = new Thickness(-8, 4, 0, 4); askToggle.FontSize = 13;
        askToggle.Click += delegate { ShowAskDetail(askDetail.Visibility != Visibility.Visible); };
        askDetail = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 190, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = Code, FontSize = 12.5, Background = Mono, Foreground = Ink, BorderThickness = new Thickness(0), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 10) };
        AutomationProperties.SetAutomationId(askDetail, "AskDetail");
        WrapPanel row = new WrapPanel();
        Button yes = MakeButton("Allow", Fill, Brushes.White, "Allow", 18), no = MakeButton("Don't allow", Mono, Ink, "Deny", 18);
        askScope = MakeButton("", Mono, Green, "AllowScope", 18);
        yes.Padding = no.Padding = askScope.Padding = new Thickness(16, 7, 16, 8); yes.Margin = no.Margin = askScope.Margin = new Thickness(0, 0, 8, 6);
        yes.Click += delegate { Answer(true, false); }; no.Click += delegate { Answer(false, false); }; askScope.Click += delegate { Answer(true, true); };
        row.Children.Add(yes); row.Children.Add(no); row.Children.Add(askScope);
        ask.Children.Add(askTitle); ask.Children.Add(askWarn); ask.Children.Add(askToggle); ask.Children.Add(askDetail); ask.Children.Add(row);
        askCard = new Border { Child = ask, Background = Card, BorderBrush = Coral, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(16),
            Padding = new Thickness(16, 12, 16, 8), Margin = new Thickness(14, 4, 14, 4), MaxWidth = Column, Visibility = Visibility.Collapsed };
    }

    void ShowAskDetail(bool on)
    {
        askDetail.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        askToggle.Content = on ? "Hide the details" : "Show exactly what I'll run";
    }

    void FillAsk(Ask a)
    {
        askTitle.Text = a.Title;
        string risks = Risks(a);
        askWarn.Text = risks; askWarn.Visibility = risks.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        askDetail.Text = a.Detail; askDetail.ScrollToHome(); ShowAskDetail(false);
        askScope.Visibility = a.Scope != null ? Visibility.Visible : Visibility.Collapsed;
        askScope.Content = a.ScopeLabel ?? "";
    }

    // The code is tucked away, so its riskier parts are spelled out. This reads the command itself, not Icarus's description of it.
    static string Risks(Ask a)
    {
        if (a.Tool != "PowerShell" && a.Tool != "Bash") return "";
        string c = a.Detail ?? ""; List<string> r = new List<string>();
        if (Regex.IsMatch(c, @"Remove-Item|Clear-(Content|Item|RecycleBin|Disk)|Format-Volume|\.Delete\(|\]::Delete|(^|[\s;|{(])(rm|rmdir|rd|del|erase|ri)\s", RegexOptions.IgnoreCase | RegexOptions.Multiline)) r.Add("delete files");
        if (Regex.IsMatch(c, @"Invoke-(WebRequest|RestMethod)|\bcurl|\bwget|\biwr\b|\birm\b|DownloadFile|DownloadString|BitsTransfer|https?://", RegexOptions.IgnoreCase)) r.Add("use the internet");
        if (Regex.IsMatch(c, @"\bwinget\b|\bmsiexec\b|\bchoco\b|Add-AppxPackage|Install-(Module|Package)", RegexOptions.IgnoreCase)) r.Add("install software");
        if (Regex.IsMatch(c, @"\breg(\.exe)?\s+(add|delete)|(Set|New|Remove)-ItemProperty|-Service\b|\bsc\.exe|\bschtasks|ScheduledTask|MpPreference|NetFirewall|\bbcdedit|RunAs", RegexOptions.IgnoreCase)) r.Add("change Windows settings");
        if (Regex.IsMatch(c, @"Stop-Process|\btaskkill|Stop-Computer|Restart-Computer|\bshutdown\b", RegexOptions.IgnoreCase)) r.Add("close programs or shut down");
        if (r.Count == 0) return "";
        return "This can " + (r.Count == 1 ? r[0] : string.Join(", ", r.Take(r.Count - 1)) + " and " + r[r.Count - 1]) + ".";
    }

    // ---- activity: steps, commands, edits and working notes; shown, never spoken ----

    string held; // text written part-way through a job, until it's clear whether it is a working note or the answer
    string lastNote; // the working note just before a step: if that step needs permission, the user should see why

    void SettleHeld(bool isAnswer)
    {
        if (held == null) return;
        string t = held; held = null;
        if (isAnswer) { Render(t); if (!stopping) Say(t); } else { Log(t, null); lastNote = t; }
    }

    void Log(string title, string detail)
    {
        bool end = AtEnd(actScroll);
        detail = (detail ?? "").Trim();
        if (detail.Length > 4000) detail = detail.Substring(0, 4000) + "\n(shortened)";
        DockPanel head = new DockPanel();
        TextBlock time = new TextBlock { Text = DateTime.Now.ToString("HH:mm"), Foreground = Faint, FontSize = 12, Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        TextBlock what = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, FontSize = 13.5 };
        DockPanel.SetDock(time, Dock.Left); head.Children.Add(time);
        StackPanel item = new StackPanel { Margin = new Thickness(0, 0, 6, 2), Tag = title + "\n" + detail };
        if (detail.Length == 0)
        {
            what.Foreground = Faint; head.Children.Add(what); head.Margin = new Thickness(12, 6, 12, 6); item.Children.Add(head);
        }
        else
        {
            TextBlock arrow = new TextBlock { Text = "\uE70D", FontFamily = Icons, FontSize = 10, Foreground = Faint, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            DockPanel.SetDock(arrow, Dock.Right); head.Children.Add(arrow); head.Children.Add(what);
            Button open = MakeButton(head, Card, Ink, "Step", 10); open.HorizontalContentAlignment = HorizontalAlignment.Stretch; open.Padding = new Thickness(10, 6, 10, 7);
            AutomationProperties.SetName(open, title);
            item.Children.Add(open); TextBox more = null; string d = detail;
            open.Click += delegate
            {
                if (more == null)
                {
                    more = new TextBox { Text = d, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = Code, FontSize = 12, Background = Mono, Foreground = Ink, BorderThickness = new Thickness(0), Padding = new Thickness(10), Margin = new Thickness(2, 2, 2, 6), Visibility = Visibility.Collapsed };
                    item.Children.Add(more);
                }
                bool show = more.Visibility != Visibility.Visible;
                more.Visibility = show ? Visibility.Visible : Visibility.Collapsed; arrow.Text = show ? "\uE70E" : "\uE70D";
            };
        }
        actList.Children.Add(item);
        while (actList.Children.Count > 400) actList.Children.RemoveAt(0);
        if (actScroll.Visibility != Visibility.Visible) { unseen++; ShowUnseen(); }
        else if (end) actScroll.ScrollToEnd();
    }

    // ---- conversation ----

    bool ChatEmpty { get { return chatList.Children.Count == 0; } }
    static string PageText(StackPanel p) { return string.Join("\n", p.Children.OfType<FrameworkElement>().Select(e => e.Tag as string ?? "")); }
    void AddChat(FrameworkElement e, bool still = false)
    {
        bool end = AtEnd(chatScroll);
        if (chips != null) { chatList.Children.Remove(chips); chips = null; }
        chatList.Children.Add(e);
        if (!still && IsLoaded && SystemParameters.ClientAreaAnimation)
        {
            TranslateTransform up = new TranslateTransform(); e.RenderTransform = up; Duration d = TimeSpan.FromMilliseconds(170);
            e.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, d)); up.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, d) { EasingFunction = new QuadraticEase() });
        }
        if (end) chatScroll.ScrollToEnd();
    }

    void Small(string t) { AddChat(new TextBlock { Text = t, Tag = t, Foreground = Faint, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 6) }); }
    void Note(string t) { AddChat(new TextBlock { Text = t, Tag = t, Foreground = Coral, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 6, 30, 6) }); }

    void ShowUser(string text) { AddChat(UserBubble(text)); chatScroll.ScrollToEnd(); }

    Border UserBubble(string text)
    {
        TextBox t = new TextBox { Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Background = Brushes.Transparent, Foreground = Ink, BorderThickness = new Thickness(0), Padding = new Thickness(0) };
        Grid inside = new Grid(); inside.Children.Add(t);
        Border made = new Border { Child = inside, Tag = text, Background = Mine, CornerRadius = new CornerRadius(18, 18, 6, 18), Padding = new Thickness(13, 9, 13, 10), Margin = new Thickness(80, 10, 6, 10), HorizontalAlignment = HorizontalAlignment.Right };
        AddBubbleButtons(made, inside); return made;
    }

    void Welcome(bool back)
    {
        if (back && updated) { Small("I've updated myself. Carry on where we left off."); ShowPast(); return; }
        if (back) { Render("Hi, I'm home. Carry on from here."); ShowPast(); return; }
        DateTime t = DateTime.Now; string name = Environment.UserName; if (name.Length > 0) name = ", " + char.ToUpper(name[0]) + name.Substring(1);
        string hello = (t.Month == 12 && t.Day == 25 ? "Merry Christmas" : t.Month == 1 && t.Day == 1 ? "Happy New Year" : t.Hour >= 5 && t.Hour < 12 ? "Good morning" : t.Hour >= 12 && t.Hour < 18 ? "Good afternoon" : "Good evening") + name;
        StackPanel all = new StackPanel { Margin = new Thickness(4, 28, 12, 0), Tag = hello + ". What can I do for you?" };
        all.Children.Add(new TextBlock { Text = hello, FontFamily = Big, FontSize = 30, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        all.Children.Add(new TextBlock { Text = "What can I do for you?", Foreground = Faint, FontSize = 16, Margin = new Thickness(0, 4, 0, 20) });
        string[][] ideas = { new[] { "\uE82F", "What can you do?" }, new[] { "\uEDA2", "What's using up my storage?" }, new[] { "\uE95E", "Is my PC running okay?" } };
        foreach (string[] idea in ideas)
        {
            string ask = idea[1]; StackPanel row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = idea[0], FontFamily = Icons, FontSize = 16, Foreground = Green, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = ask, VerticalAlignment = VerticalAlignment.Center });
            Button b = MakeButton(row, Mono, Ink, "Idea", 14); b.HorizontalContentAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0, 0, 0, 8); b.Padding = new Thickness(14, 10, 14, 11); AutomationProperties.SetName(b, ask);
            b.Click += delegate { byVoice = false; SendText(ask); }; all.Children.Add(b);
        }
        chips = all; chatList.Children.Add(all);
    }

    // Icarus's own face, beside what it says.
    static FrameworkElement Face()
    {
        Canvas c = new Canvas { Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-36, 2, 0, 0), IsHitTestVisible = false };
        Action<string, double, double, double, double, double> put = delegate(string colour, double x, double y, double w, double h, double r) { Rectangle s = new Rectangle { Fill = Fixed(colour), Width = w, Height = h, RadiusX = r, RadiusY = r }; Canvas.SetLeft(s, x); Canvas.SetTop(s, y); c.Children.Add(s); };
        put("#D9482B", 0, 0, 24, 24, 7.5); put("#F6EFE0", 3.5, 5, 17, 11, 4.5); put("#1D2B26", 7.5, 7.7, 2.6, 5.4, 1.3); put("#1D2B26", 14, 7.7, 2.6, 5.4, 1.3);
        return c;
    }
    static Bubble NewBubble()
    {
        RichTextBox t = new RichTextBox { IsReadOnly = true, IsDocumentEnabled = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = Ink, Padding = new Thickness(0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        t.Document = new FlowDocument { FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), FontSize = 14, PagePadding = new Thickness(0), Foreground = Ink, TextAlignment = TextAlignment.Left };
        Grid inside = new Grid(); inside.Children.Add(t);
        Bubble made = new Bubble { Text = t, Frame = new Border { Child = inside, Background = Brushes.Transparent,
            Padding = new Thickness(38, 2, 8, 4), Margin = new Thickness(0, 8, 30, 8), HorizontalAlignment = HorizontalAlignment.Left } };
        inside.Children.Add(CopyButton(made.Frame)); inside.Children.Add(Face());
        return made;
    }

    static void FillBubble(Bubble b, string md)
    {
        b.Frame.Tag = md; b.Text.Document.Blocks.Clear(); RenderInto(b.Text.Document.Blocks, md);
        // Text boxes take all the width they are given, so work out how much the words need.
        double widest = 20;
        foreach (Paragraph p in b.Text.Document.Blocks.OfType<Paragraph>())
        {
            string s = new TextRange(p.ContentStart, p.ContentEnd).Text;
            Typeface face = new Typeface(p.FontFamily, FontStyles.Normal, p.Inlines.OfType<Bold>().Any() ? FontWeights.Bold : p.FontWeight, FontStretches.Normal);
            FormattedText f = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, p.FontSize, Ink, 1.0);
            widest = Math.Max(widest, f.WidthIncludingTrailingWhitespace + p.Margin.Left + p.Padding.Left + p.Padding.Right);
        }
        b.Frame.MaxWidth = widest + 46 + 16;
    }

    bool replacing;
    void Render(string md) { lastAnswer = md; Bubble b = NewBubble(); FillBubble(b, md); AddChat(b.Frame, replacing); replacing = false; }

    void Stream(string t)
    {
        bool end = AtEnd(chatScroll);
        liveText += t;
        if (live == null) { live = NewBubble(); FillBubble(live, Unmark(liveText)); AddChat(live.Frame); return; }
        FillBubble(live, Unmark(liveText));
        if (end) chatScroll.ScrollToEnd();
    }

    // The finished message replaces the one that was being written.
    void DropLive() { if (live != null) { chatList.Children.Remove(live.Frame); live = null; liveText = ""; replacing = true; } }

    static void RenderInto(BlockCollection to, string md)
    {
        StringBuilder code = null;
        foreach (string raw in md.Replace("\r", "").Split('\n'))
        {
            string l = raw;
            if (l.TrimStart().StartsWith("```"))
            {
                if (code == null) code = new StringBuilder(); else { AddCode(to, code.ToString()); code = null; }
                continue;
            }
            if (code != null) { code.AppendLine(l); continue; }
            if (l.Trim().Length == 0) continue;
            Paragraph p = new Paragraph { Margin = new Thickness(0, 3, 0, 4), LineHeight = 21, TextAlignment = TextAlignment.Left };
            Match h = Regex.Match(l, @"^#{1,6}\s+(.*)$"), li = Regex.Match(l, @"^(\s*)([-*]|\d+\.)\s+(.*)$");
            if (h.Success) { p.FontWeight = FontWeights.SemiBold; p.FontSize = 16; p.Margin = new Thickness(0, 8, 0, 4); l = h.Groups[1].Value; }
            else if (li.Success)
            {
                string mark = li.Groups[2].Value;
                p.Margin = new Thickness(18 + li.Groups[1].Length * 6, 2, 0, 2); p.TextIndent = -16;
                p.Inlines.Add(new Run((char.IsDigit(mark[0]) ? mark : "\u2022") + "  ") { Foreground = Green });
                l = li.Groups[3].Value;
            }
            Inline(p, l); to.Add(p);
        }
        if (code != null) AddCode(to, code.ToString());
    }

    static void AddCode(BlockCollection to, string c)
    {
        to.Add(new Paragraph(new Run(c.TrimEnd())) { FontFamily = Code, FontSize = 12.5, Background = Mono, Padding = new Thickness(10), Margin = new Thickness(0, 6, 0, 6) });
    }

    static void Inline(Paragraph p, string l)
    {
        int at = 0;
        foreach (Match m in Regex.Matches(l, @"\*\*(?<b>.+?)\*\*|`(?<c>[^`]+)`|\[(?<t>[^\]]+)\]\((?<u>https?://[^)\s]+)\)|(?<u2>https?://[^\s)<>]+)"))
        {
            if (m.Index > at) p.Inlines.Add(new Run(l.Substring(at, m.Index - at)));
            at = m.Index + m.Length;
            if (m.Groups["b"].Success) p.Inlines.Add(new Bold(new Run(m.Groups["b"].Value)));
            else if (m.Groups["c"].Success) p.Inlines.Add(new Run(m.Groups["c"].Value) { FontFamily = Code, Background = Mono });
            else
            {
                string url = m.Groups["u"].Success ? m.Groups["u"].Value : m.Groups["u2"].Value;
                Uri uri;
                if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) { p.Inlines.Add(new Run(m.Value)); continue; }
                Hyperlink a = new Hyperlink(new Run(m.Groups["t"].Success ? m.Groups["t"].Value : url)) { NavigateUri = uri, Foreground = Green, ToolTip = url, Cursor = Cursors.Hand };
                a.RequestNavigate += delegate { Process.Start(uri.AbsoluteUri); };
                p.Inlines.Add(a);
            }
        }
        if (at < l.Length) p.Inlines.Add(new Run(l.Substring(at)));
    }
}
