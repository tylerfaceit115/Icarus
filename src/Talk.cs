// Icarus's mouth: a natural voice (Kokoro) that runs on this PC and can be paused or cut off at any moment.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using SherpaOnnx;

// Finds the speech toolkit in the talk folder. Must run before anything uses it.
static class Talk
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryEx(string file, IntPtr none, uint flags);
    public static string Dir; public static bool Ready;

    public static void Load(string house)
    {
        Dir = Path.Combine(house, "talk");
        // Version 1.13.8 on purpose: from 2.0 on, words missing from the dictionary ("what's", names) are silently skipped.
        string managed = Path.Combine(Dir, @"toolkit-1.13.8\managed\lib\net45\sherpa-onnx.dll");
        string native = Path.Combine(Dir, @"toolkit-1.13.8\native\runtimes\win-x64\native");
        if (!File.Exists(managed) || !File.Exists(Path.Combine(Dir, @"kokoro\model.onnx")) || !File.Exists(Path.Combine(Dir, @"parakeet\encoder.int8.onnx"))) return;
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object s, ResolveEventArgs e)
        {
            return new AssemblyName(e.Name).Name == "sherpa-onnx" ? Assembly.LoadFrom(managed) : null;
        };
        // By full path, so Windows' own older onnxruntime.dll isn't picked up instead.
        Ready = LoadLibraryEx(Path.Combine(native, "onnxruntime.dll"), IntPtr.Zero, 8) != IntPtr.Zero
            && LoadLibraryEx(Path.Combine(native, "sherpa-onnx-c-api.dll"), IntPtr.Zero, 8) != IntPtr.Zero;
    }

    // The toolkit's settings hold their defaults in constructors that this older compiler would skip.
    public static T New<T>() where T : struct
    {
        ConstructorInfo c = typeof(T).GetConstructor(Type.EmptyTypes);
        return c == null ? default(T) : (T)c.Invoke(null);
    }

    public static string In(string part) { return Path.Combine(Dir, part); }
}

[StructLayout(LayoutKind.Sequential, Pack = 2)]
struct WaveFormat
{
    public ushort Tag, Channels; public uint Rate, BytesPerSec; public ushort Align, Bits, Extra;
    public static WaveFormat Mono(int rate) { return new WaveFormat { Tag = 1, Channels = 1, Rate = (uint)rate, BytesPerSec = (uint)rate * 2, Align = 2, Bits = 16 }; }
}
[StructLayout(LayoutKind.Sequential)]
struct WaveHeader { public IntPtr Data; public uint Length, Recorded; public IntPtr User; public uint Flags, Loops; public IntPtr Next, Reserved; }

class Mouth
{
    [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, uint device, ref WaveFormat f, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h, IntPtr header, int size);
    [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h, IntPtr header, int size);
    [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h, IntPtr header, int size);
    [DllImport("winmm.dll")] static extern int waveOutPause(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveOutRestart(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);

    class Line { public string Text; public short[] Sound; public int Turn; }

    public static readonly int[] Voices = { 26, 24, 25, 21, 22, 3, 2, 16, 18 };
    public static readonly string[] Names = { "George", "Daniel", "Fable", "Emma", "Isabella", "Heart", "Bella", "Michael", "Puck" };

    readonly BlockingCollection<Line> lines = new BlockingCollection<Line>(), sounds = new BlockingCollection<Line>();
    volatile int turn, making, voice; volatile bool stopped, playing, told;
    public volatile bool Paused;
    public Action<string> OnTrouble;
    int rate = 24000; string recent = ""; DateTime lastSound = DateTime.MinValue;

    public Mouth(int voiceIndex) { voice = voiceIndex >= 0 && voiceIndex < Voices.Length ? voiceIndex : 0; }
    public int Voice { get { return voice; } set { voice = value; } }
    public bool Talking { get { return making > 0 || sounds.Count > 0 || playing; } }

    public void Start() { Run(Make); Run(Play); }
    static void Run(ThreadStart work) { Thread t = new Thread(work); t.IsBackground = true; t.Start(); }
    public void Stop() { stopped = true; turn++; }

    public void Say(string text)
    {
        // Long sentences go in shorter breaths, so the first words come out sooner.
        foreach (string part in Regex.Split(text, text.Length > 160 ? @"(?<=[,;:.!?])\s+(?=.{25})" : @"\r?\n"))
        {
            if (!Regex.IsMatch(part, @"\w")) continue;
#pragma warning disable 420
            Interlocked.Increment(ref making);
#pragma warning restore 420
            lines.Add(new Line { Text = part.Trim(), Turn = turn });
        }
    }

    // Stop at once and forget anything still waiting to be said.
    public void Hush() { turn++; Paused = false; }

    void Trouble(string t) { Action<string> a = OnTrouble; if (!told && a != null) { told = true; a(t); } }

    // ---- making the sound ----

    static OfflineTts Load(bool british)
    {
        OfflineTtsConfig c = Talk.New<OfflineTtsConfig>();
        c.Model.Kokoro.Model = Talk.In(@"kokoro\model.onnx");
        c.Model.Kokoro.Voices = Talk.In(@"kokoro\voices.bin");
        c.Model.Kokoro.Tokens = Talk.In(@"kokoro\tokens.txt");
        c.Model.Kokoro.DataDir = Talk.In(@"kokoro\espeak-ng-data");
        c.Model.Kokoro.Lexicon = Talk.In(british ? @"kokoro\lexicon-gb-en.txt" : @"kokoro\lexicon-us-en.txt");
        c.Model.NumThreads = 6; c.Model.Provider = "cpu"; c.Model.Debug = 0;
        c.MaxNumSentences = 1;
        return new OfflineTts(c);
    }

    void Make()
    {
        OfflineTts tts = null; bool british = true;
        try
        {
            british = Voices[voice] >= 20; tts = Load(british); rate = tts.SampleRate;
            tts.Generate("Hello there.", 1f, Voices[voice]).Dispose(); // warm up, so the first real sentence is quick
        }
        catch (Exception x) { Trouble("My voice didn't start: " + x.Message); }
        foreach (Line l in lines.GetConsumingEnumerable())
        {
            try
            {
                if (stopped) return;
                if (tts == null || l.Turn != turn) continue;
                int id = Voices[voice];
                if (id >= 20 != british) { tts.Dispose(); british = id >= 20; tts = Load(british); }
                OfflineTtsGeneratedAudio a = tts.Generate(l.Text, 1.05f, id);
                try { l.Sound = Trim(a.Samples); } finally { a.Dispose(); }
                if (l.Turn == turn && l.Sound.Length > 0) sounds.Add(l);
            }
            catch (Exception x) { Trouble("I had trouble speaking: " + x.Message); }
            finally
            {
#pragma warning disable 420
                Interlocked.Decrement(ref making);
#pragma warning restore 420
            }
        }
    }

    // Cut the long silences around each sentence down to a natural pause.
    short[] Trim(float[] s)
    {
        int a = 0, b = s.Length - 1;
        while (a < b && Math.Abs(s[a]) < 0.006f) a++;
        while (b > a && Math.Abs(s[b]) < 0.006f) b--;
        if (b - a < rate / 50) return new short[0];
        a = Math.Max(0, a - rate / 50); b = Math.Min(s.Length - 1, b + rate / 25);
        short[] r = new short[b - a + 1 + rate / 6];
        for (int i = a; i <= b; i++) r[i - a] = (short)(Math.Max(-1f, Math.Min(1f, s[i])) * 32000);
        return r;
    }

    // ---- playing it ----

    void Play()
    {
        while (!stopped)
        {
            Line l;
            if (!sounds.TryTake(out l, 200)) continue;
            if (l.Turn != turn) continue;
            playing = true;
            try { if (!PlayFrom(l)) Trouble("I can't find anywhere to play sound. Check your headset or speakers."); }
            catch (Exception x) { Trouble("I had trouble playing sound: " + x.Message); }
            lastSound = DateTime.UtcNow; playing = false;
        }
    }

    void Remember(string t) { lock (sounds) { recent = (recent + " " + t); if (recent.Length > 900) recent = recent.Substring(recent.Length - 900); } }

    bool PlayFrom(Line now)
    {
        const int count = 5; int piece = rate / 25, bytes = piece * 2, size = Marshal.SizeOf(typeof(WaveHeader)); // 40 ms pieces
        WaveFormat f = WaveFormat.Mono(rate);
        using (AutoResetEvent ready = new AutoResetEvent(false))
        {
            IntPtr h;
            if (waveOutOpen(out h, 0xFFFFFFFF, ref f, ready.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, 0x50000) != 0) return false;
            IntPtr block = Marshal.AllocHGlobal(count * (size + bytes)); bool[] used = new bool[count];
            try
            {
                for (int i = 0; i < count; i++)
                {
                    Marshal.StructureToPtr(new WaveHeader { Data = block + count * size + i * bytes, Length = (uint)bytes }, block + i * size, false);
                    if (waveOutPrepareHeader(h, block + i * size, size) != 0) return false;
                }
                int mine = now.Turn, at = 0; bool held = false; DateTime quiet = DateTime.MaxValue;
                Remember(now.Text);
                while (!stopped && mine == turn)
                {
                    if (Paused != held) { held = Paused; if (held) waveOutPause(h); else waveOutRestart(h); }
                    if (held) { Thread.Sleep(15); continue; }
                    bool busy = false;
                    for (int i = 0; i < count; i++)
                    {
                        IntPtr head = block + i * size;
                        if (used[i] && (((WaveHeader)Marshal.PtrToStructure(head, typeof(WaveHeader))).Flags & 1) == 0) { busy = true; continue; }
                        used[i] = false;
                        if (now == null)
                        {
                            Line next;
                            if (!sounds.TryTake(out next)) continue;
                            if (next.Turn != turn) continue;
                            now = next; at = 0; Remember(now.Text);
                        }
                        short[] part = new short[piece];
                        int n = Math.Min(piece, now.Sound.Length - at);
                        Array.Copy(now.Sound, at, part, 0, n); at += n;
                        if (at >= now.Sound.Length) now = null;
                        Marshal.Copy(part, 0, block + count * size + i * bytes, piece);
                        if (waveOutWrite(h, head, size) != 0) return false;
                        used[i] = busy = true;
                    }
                    if (busy) quiet = DateTime.MaxValue;
                    else if (quiet == DateTime.MaxValue) quiet = DateTime.UtcNow;
                    else if (making == 0 && (DateTime.UtcNow - quiet).TotalMilliseconds > 120) return true;
                    ready.WaitOne(15);
                }
                return true;
            }
            finally
            {
                waveOutReset(h);
                for (int i = 0; i < count; i++) waveOutUnprepareHeader(h, block + i * size, size);
                if (waveOutClose(h) == 0) Marshal.FreeHGlobal(block);
            }
        }
    }

    // ---- telling my own voice apart from the user's ----

    static string[] Words(string t) { return Regex.Matches(t.ToLowerInvariant(), @"[a-z0-9']+").Cast<Match>().Select(m => m.Value).ToArray(); }

    // True if this is just the microphone picking up what Icarus is saying through loudspeakers.
    public bool IsEcho(string text)
    {
        if (!playing && (DateTime.UtcNow - lastSound).TotalSeconds > 1.5) return false;
        string[] said, heard = Words(text);
        lock (sounds) said = Words(recent);
        if (heard.Length < 3) return false; // too short to tell; treat it as the user
        if ((" " + string.Join(" ", said) + " ").Contains(" " + string.Join(" ", heard) + " ")) return true;
        HashSet<string> set = new HashSet<string>(said);
        return heard.Length >= 5 && heard.Count(set.Contains) >= heard.Length * 0.8;
    }
}
