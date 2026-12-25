// jhands.exe - J's eyes, mouse and keyboard. Compiled with the C# 5 compiler that ships with Windows.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

static class Hands
{
    const int PicWidth = 1280; // screenshots are scaled to this width; click coordinates use the same scale

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public int mouseData; public uint dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit)] struct UNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public UNION u; }

    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr v);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int val, int size);

    class Fail : Exception { public Fail(string m) : base(m) { } }

    static int Main(string[] args)
    {
        try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            if (args.Length == 0) { Usage(); return 1; }
            Run(args[0].ToLowerInvariant(), args.Skip(1).ToArray());
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine("FAILED: " + e.Message);
            return 1;
        }
    }

    static void Usage()
    {
        Console.WriteLine("look [monitor] | zoom monitor x y w h | windows | focus title | tuck");
        Console.WriteLine("move|click|double|right monitor x y | drag monitor x1 y1 x2 y2 | scroll monitor x y notches");
        Console.WriteLine("type <window title> <text> | key <window title> ctrl+s");
    }

    static void Run(string cmd, string[] a)
    {
        switch (cmd)
        {
            case "look": Look(a.Length > 0 ? Int(a, 0) : 1); break;
            case "zoom": Zoom(a); break;
            case "windows": ListWindows(); break;
            case "focus": Focus(string.Join(" ", a)); break;
            case "tuck": Tuck(); break;
            case "move": { Point p = Spot(a, 0); Aim(p); Console.WriteLine("Moved."); break; }
            case "click": { Aim(Spot(a, 0)); Mouse(0x2); Mouse(0x4); Console.WriteLine("Clicked."); break; }
            case "right": { Aim(Spot(a, 0)); Mouse(0x8); Mouse(0x10); Console.WriteLine("Right-clicked."); break; }
            case "double": { Aim(Spot(a, 0)); Mouse(0x2); Mouse(0x4); Thread.Sleep(60); Mouse(0x2); Mouse(0x4); Console.WriteLine("Double-clicked."); break; }
            case "drag": Drag(a); break;
            case "scroll":
                Aim(Spot(a, 0));
                Send(new INPUT { type = 0, u = new UNION { mi = new MOUSEINPUT { mouseData = Int(a, 3) * 120, dwFlags = 0x800 } } });
                Console.WriteLine("Scrolled."); break;
            case "type": GuardKeys(a); TypeText(string.Join(" ", a.Skip(1))); break;
            case "key": GuardKeys(a); Key(string.Join("", a.Skip(1))); break;
            default: Usage(); throw new Fail("unknown command '" + cmd + "'");
        }
    }

    static int Int(string[] a, int i)
    {
        int v;
        if (i >= a.Length || !int.TryParse(a[i], out v)) throw new Fail("expected a whole number as argument " + (i + 1));
        return v;
    }

    // ---- eyes ----

    static Screen Monitor(int n)
    {
        // Monitor 1 is always the primary one.
        Screen[] s = Screen.AllScreens.OrderByDescending(x => x.Primary).ThenBy(x => x.Bounds.X).ToArray();
        if (n < 1 || n > s.Length) throw new Fail("there are " + s.Length + " monitor(s); asked for " + n);
        return s[n - 1];
    }

    static double Scale(Screen s) { return Math.Max(1.0, s.Bounds.Width / (double)PicWidth); }

    static string OutFile(string name)
    {
        string dir = Path.Combine(Path.GetTempPath(), "J");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, name);
    }

    static void Capture(Rectangle r, int w, int h, string file)
    {
        using (Bitmap full = new Bitmap(r.Width, r.Height, PixelFormat.Format24bppRgb))
        {
            using (Graphics g = Graphics.FromImage(full)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
            using (Bitmap small = new Bitmap(w, h, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(small))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(full, 0, 0, w, h);
                }
                small.Save(file, ImageFormat.Png);
            }
        }
    }

    static void Look(int n)
    {
        Screen s = Monitor(n);
        double k = Scale(s);
        int w = (int)(s.Bounds.Width / k), h = (int)(s.Bounds.Height / k);
        string file = OutFile("look-" + n + ".png");
        Capture(s.Bounds, w, h, file);
        Console.WriteLine("Saved " + file + " (" + w + "x" + h + ", monitor " + n + " of " + Screen.AllScreens.Length + "). Read that file to see it. Use its pixel coordinates for clicks.");
    }

    static void Zoom(string[] a)
    {
        int n = Int(a, 0);
        Screen s = Monitor(n);
        double k = Scale(s);
        Rectangle r = new Rectangle(s.Bounds.X + (int)(Int(a, 1) * k), s.Bounds.Y + (int)(Int(a, 2) * k), (int)(Int(a, 3) * k), (int)(Int(a, 4) * k));
        r.Intersect(s.Bounds);
        if (r.Width < 1 || r.Height < 1) throw new Fail("that area is outside the monitor");
        double up = Math.Min(3.0, PicWidth / (double)r.Width);
        string file = OutFile("zoom.png");
        Capture(r, (int)(r.Width * up), (int)(r.Height * up), file);
        Console.WriteLine("Saved " + file + ". It is a close-up: do not use its coordinates for clicks.");
    }

    // ---- windows ----

    static string Title(IntPtr h) { StringBuilder sb = new StringBuilder(512); GetWindowText(h, sb, 512); return sb.ToString(); }

    static string Owner(IntPtr h)
    {
        uint pid; GetWindowThreadProcessId(h, out pid);
        try { return Process.GetProcessById((int)pid).ProcessName; } catch { return "?"; }
    }

    static List<IntPtr> Windows()
    {
        List<IntPtr> list = new List<IntPtr>();
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            int cloaked = 0;
            DwmGetWindowAttribute(h, 14, out cloaked, 4);
            if (IsWindowVisible(h) && cloaked == 0 && Title(h).Length > 0) list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    static void ListWindows()
    {
        IntPtr front = GetForegroundWindow();
        foreach (IntPtr h in Windows())
            Console.WriteLine((h == front ? "* " : "  ") + "[" + Owner(h) + "] " + Title(h) + (IsIconic(h) ? " (minimised)" : ""));
    }

    static void Focus(string title)
    {
        if (title.Trim().Length == 0) throw new Fail("give part of a window title");
        IntPtr h = Windows().FirstOrDefault(x => !IsJ(x) && Title(x).IndexOf(title, StringComparison.OrdinalIgnoreCase) >= 0);
        if (h == IntPtr.Zero) throw new Fail("no window title contains '" + title + "'");
        if (IsIconic(h)) ShowWindow(h, 9);
        // Windows only lets a program change the front window right after input, so tap Alt first.
        Send(Vk(0x12, false)); Send(Vk(0x12, true));
        SetForegroundWindow(h);
        Thread.Sleep(250);
        if (GetForegroundWindow() != h) throw new Fail("Windows would not bring '" + Title(h) + "' to the front");
        Console.WriteLine("In front: " + Title(h));
    }

    static void Tuck()
    {
        foreach (IntPtr h in Windows()) if (IsJ(h)) ShowWindow(h, 6);
        Console.WriteLine("J's window is minimised.");
    }

    // ---- J must never press its own Allow button ----

    static bool IsJ(IntPtr h) { return string.Equals(Owner(h), "J", StringComparison.OrdinalIgnoreCase); }

    static void GuardPoint(Point p)
    {
        IntPtr h = GetAncestor(WindowFromPoint(new POINT { X = p.X, Y = p.Y }), 2);
        if (IsJ(h)) throw new Fail("J's own window covers that spot, and J may not click itself. Run 'tuck' first.");
    }

    static void GuardKeys(string[] a)
    {
        if (a.Length < 2 || a[0].Trim().Length == 0) throw new Fail("name the target window first: type 'window title' 'text'");
        IntPtr front = GetForegroundWindow();
        if (IsJ(front)) throw new Fail("J's own window has the keyboard. Use 'focus <title>' to pick the target window first.");
        if (Title(front).IndexOf(a[0], StringComparison.OrdinalIgnoreCase) < 0) throw new Fail("nothing was pressed: the window in front is '" + Title(front) + "', not '" + a[0] + "'");
    }

    // ---- mouse ----

    static Point Spot(string[] a, int at)
    {
        Screen s = Monitor(Int(a, 0));
        return ToScreen(s, Int(a, at + 1), Int(a, at + 2));
    }

    static Point ToScreen(Screen s, int x, int y)
    {
        double k = Scale(s);
        Point p = new Point(s.Bounds.X + (int)(x * k), s.Bounds.Y + (int)(y * k));
        if (!s.Bounds.Contains(p)) throw new Fail("that point is outside the monitor");
        return p;
    }

    static void Aim(Point p)
    {
        GuardPoint(p);
        if (!SetCursorPos(p.X, p.Y)) throw new Fail("could not move the mouse");
        Thread.Sleep(60);
    }

    static void Mouse(uint flags) { Send(new INPUT { type = 0, u = new UNION { mi = new MOUSEINPUT { dwFlags = flags } } }); Thread.Sleep(20); }

    static void Drag(string[] a)
    {
        Screen s = Monitor(Int(a, 0));
        Point from = ToScreen(s, Int(a, 1), Int(a, 2)), to = ToScreen(s, Int(a, 3), Int(a, 4));
        GuardPoint(to);
        Aim(from);
        Mouse(0x2);
        try
        {
            for (int i = 1; i <= 20; i++)
            {
                SetCursorPos(from.X + (to.X - from.X) * i / 20, from.Y + (to.Y - from.Y) * i / 20);
                Thread.Sleep(15);
            }
        }
        finally { Mouse(0x4); }
        Console.WriteLine("Dragged.");
    }

    // ---- keyboard ----

    static void Send(params INPUT[] inputs)
    {
        if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT))) != inputs.Length)
            throw new Fail("Windows blocked the input (this happens with apps running as administrator)");
    }

    static INPUT Vk(ushort vk, bool up)
    {
        bool ext = (vk >= 0x21 && vk <= 0x28) || vk == 0x2D || vk == 0x2E || vk == 0x5B;
        return new INPUT { type = 1, u = new UNION { ki = new KEYBDINPUT { wVk = vk, dwFlags = (up ? 2u : 0u) | (ext ? 1u : 0u) } } };
    }

    static void TypeText(string text)
    {
        IntPtr target = GetForegroundWindow();
        foreach (char c in text.Replace("\r\n", "\n"))
        {
            // Stop if the front window changes, so text never lands in the wrong place.
            if (GetForegroundWindow() != target) throw new Fail("the front window changed while typing, so typing stopped part-way");
            if (c == '\n') Send(Vk(0x0D, false), Vk(0x0D, true));
            else Send(
                new INPUT { type = 1, u = new UNION { ki = new KEYBDINPUT { wScan = c, dwFlags = 4 } } },
                new INPUT { type = 1, u = new UNION { ki = new KEYBDINPUT { wScan = c, dwFlags = 6 } } });
            Thread.Sleep(8);
        }
        Console.WriteLine("Typed " + text.Length + " characters into: " + Title(target));
    }

    static ushort Code(string k)
    {
        switch (k)
        {
            case "ctrl": return 0x11; case "alt": return 0x12; case "shift": return 0x10; case "win": return 0x5B;
            case "enter": return 0x0D; case "tab": return 0x09; case "esc": case "escape": return 0x1B; case "space": return 0x20;
            case "backspace": return 0x08; case "delete": return 0x2E; case "insert": return 0x2D;
            case "home": return 0x24; case "end": return 0x23; case "pageup": return 0x21; case "pagedown": return 0x22;
            case "left": return 0x25; case "up": return 0x26; case "right": return 0x27; case "down": return 0x28;
        }
        if (k.Length == 1 && char.IsLetterOrDigit(k[0]) && k[0] < 128) return (ushort)char.ToUpperInvariant(k[0]);
        int f;
        if (k.StartsWith("f") && int.TryParse(k.Substring(1), out f) && f >= 1 && f <= 12) return (ushort)(0x6F + f);
        throw new Fail("unknown key '" + k + "'");
    }

    static void Key(string combo)
    {
        ushort[] codes = combo.ToLowerInvariant().Split('+').Select(x => Code(x.Trim())).ToArray();
        foreach (ushort c in codes) Send(Vk(c, false));
        foreach (ushort c in codes.Reverse()) Send(Vk(c, true));
        Console.WriteLine("Pressed " + combo + ".");
    }
}
