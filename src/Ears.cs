// Icarus's ears: microphone -> speech detector (Silero) -> speech to text (Parakeet), all on this PC.
// Sound is only ever held in memory. Nothing is saved, and nothing is sent off this PC from here.
using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using SherpaOnnx;

class Ears
{
    [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr h, uint device, ref WaveFormat f, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] static extern int waveInPrepareHeader(IntPtr h, IntPtr header, int size);
    [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(IntPtr h, IntPtr header, int size);
    [DllImport("winmm.dll")] static extern int waveInAddBuffer(IntPtr h, IntPtr header, int size);
    [DllImport("winmm.dll")] static extern int waveInStart(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveInReset(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveInClose(IntPtr h);

    public const int Frame = 512; // samples at 16 kHz: the 32 ms the speech detector works in

    class Piece { public float[] Sound; public DateTime From, To; }

    readonly BlockingCollection<Piece> pieces = new BlockingCollection<Piece>();
    volatile bool stopped, told, hearing; volatile int waiting; DateTime started;
    public Action<string, DateTime, DateTime> OnText;
    public Action<bool> OnHearing;
    public Action<string> OnTrouble;

    // Someone is speaking, or something they said is still being worked out.
    public bool Busy { get { return hearing || waiting > 0; } }

    public void Start() { Run(Listen); Run(Understand); }
    static void Run(ThreadStart work) { Thread t = new Thread(work); t.IsBackground = true; t.Start(); }
    public void Stop() { stopped = true; OnText = null; OnHearing = null; OnTrouble = null; try { pieces.CompleteAdding(); } catch { } }
    void Trouble(string t) { Action<string> a = OnTrouble; if (!told && a != null) { told = true; a(t); } }

    // ---- noticing speech ----

    public static VoiceActivityDetector MakeDetector()
    {
        VadModelConfig c = Talk.New<VadModelConfig>();
        c.SileroVad.Model = Talk.In("silero_vad.onnx");
        c.SileroVad.Threshold = 0.5f; c.SileroVad.MinSpeechDuration = 0.15f; c.SileroVad.MinSilenceDuration = 0.5f;
        c.SileroVad.MaxSpeechDuration = 25f; c.SileroVad.WindowSize = Frame;
        c.SampleRate = 16000; c.NumThreads = 1; c.Provider = "cpu"; c.Debug = 0;
        return new VoiceActivityDetector(c, 60f);
    }

    readonly System.Collections.Generic.List<float[]> take = new System.Collections.Generic.List<float[]>();

    public void Feed(VoiceActivityDetector vad, short[] s)
    {
        float[] f = new float[s.Length];
        for (int i = 0; i < s.Length; i++) f[i] = s[i] / 32768f;
        vad.AcceptWaveform(f);
        bool now = vad.IsSpeechDetected();
        if (now && !hearing) started = DateTime.UtcNow;
        // Keep half a second from before speech was noticed, or the first sound of a word gets clipped.
        take.Add(f);
        if (!now && vad.IsEmpty()) while (take.Count > 16) take.RemoveAt(0);
        while (!vad.IsEmpty())
        {
            vad.Pop();
            float[] sound = new float[take.Count * Frame];
            for (int i = 0; i < take.Count; i++) Array.Copy(take[i], 0, sound, i * Frame, Frame);
            take.Clear();
            if (sound.Length == 0) continue;
#pragma warning disable 420
            Interlocked.Increment(ref waiting);
#pragma warning restore 420
            try { pieces.Add(new Piece { Sound = sound, From = started, To = DateTime.UtcNow }); } catch { return; }
        }
        SetHearing(now);
    }

    void SetHearing(bool on)
    {
        if (on == hearing) return;
        hearing = on; Action<bool> a = OnHearing; if (a != null) a(on);
    }

    void Listen()
    {
        try
        {
            using (VoiceActivityDetector vad = MakeDetector())
                while (!stopped)
                {
                    // Returns if the microphone is missing or unplugged; keep trying so it comes back by itself.
                    if (!Capture(delegate(short[] s) { Feed(vad, s); })) Trouble("I can't hear your microphone. Check it's switched on and plugged in, and I'll pick it up again by myself.");
                    vad.Reset(); SetHearing(false);
                    for (int i = 0; i < 20 && !stopped; i++) Thread.Sleep(100);
                }
        }
        catch (Exception x) { SetHearing(false); Trouble("My ears stopped working: " + x.Message); }
    }

    bool Capture(Action<short[]> feed)
    {
        const int count = 10, bytes = Frame * 2;
        int size = Marshal.SizeOf(typeof(WaveHeader));
        WaveFormat f = WaveFormat.Mono(16000);
        using (AutoResetEvent ready = new AutoResetEvent(false))
        {
            IntPtr h;
            if (waveInOpen(out h, 0xFFFFFFFF, ref f, ready.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, 0x50000) != 0) return false;
            IntPtr block = Marshal.AllocHGlobal(count * (size + bytes));
            try
            {
                for (int i = 0; i < count; i++)
                {
                    IntPtr head = block + i * size;
                    Marshal.StructureToPtr(new WaveHeader { Data = block + count * size + i * bytes, Length = bytes }, head, false);
                    if (waveInPrepareHeader(h, head, size) != 0 || waveInAddBuffer(h, head, size) != 0) return false;
                }
                if (waveInStart(h) != 0) return false;
                int next = 0; DateTime last = DateTime.UtcNow;
                while (!stopped)
                {
                    ready.WaitOne(500);
                    while (!stopped)
                    {
                        IntPtr head = block + next * size;
                        WaveHeader d = (WaveHeader)Marshal.PtrToStructure(head, typeof(WaveHeader));
                        if ((d.Flags & 1) == 0) break; // not filled yet
                        last = DateTime.UtcNow;
                        if (d.Recorded == bytes)
                        {
                            short[] s = new short[Frame];
                            Marshal.Copy(d.Data, s, 0, s.Length);
                            feed(s); told = false;
                        }
                        if (waveInAddBuffer(h, head, size) != 0) return false;
                        next = (next + 1) % count;
                    }
                    if ((DateTime.UtcNow - last).TotalSeconds > 3) return false;
                }
                return true;
            }
            finally
            {
                waveInReset(h);
                for (int i = 0; i < count; i++) waveInUnprepareHeader(h, block + i * size, size);
                if (waveInClose(h) == 0) Marshal.FreeHGlobal(block);
            }
        }
    }

    // ---- understanding it ----

    public static OfflineRecognizer MakeRecogniser()
    {
        OfflineRecognizerConfig c = Talk.New<OfflineRecognizerConfig>();
        c.FeatConfig.SampleRate = 16000; c.FeatConfig.FeatureDim = 80;
        c.ModelConfig.Transducer.Encoder = Talk.In(@"parakeet\encoder.int8.onnx");
        c.ModelConfig.Transducer.Decoder = Talk.In(@"parakeet\decoder.int8.onnx");
        c.ModelConfig.Transducer.Joiner = Talk.In(@"parakeet\joiner.int8.onnx");
        c.ModelConfig.Tokens = Talk.In(@"parakeet\tokens.txt");
        c.ModelConfig.ModelType = "nemo_transducer"; c.ModelConfig.NumThreads = 4; c.ModelConfig.Provider = "cpu"; c.ModelConfig.Debug = 0;
        c.DecodingMethod = "greedy_search";
        return new OfflineRecognizer(c);
    }

    public static string Recognise(OfflineRecognizer r, float[] sound)
    {
        // A little silence at each end stops the first and last words being clipped.
        float[] padded = new float[sound.Length + 8000];
        Array.Copy(sound, 0, padded, 3200, sound.Length);
        using (OfflineStream s = r.CreateStream())
        {
            s.AcceptWaveform(16000, padded); r.Decode(s);
            return Clean(s.Result.Text ?? "");
        }
    }

    void Understand()
    {
        try
        {
            using (OfflineRecognizer r = MakeRecogniser())
            {
                Recognise(r, new float[16000]); // warm up
                foreach (Piece p in pieces.GetConsumingEnumerable())
                {
                    if (stopped) return;
                    try { string t = Recognise(r, p.Sound); Action<string, DateTime, DateTime> a = OnText; if (a != null) a(t, p.From, p.To); }
                    finally
                    {
#pragma warning disable 420
                        Interlocked.Decrement(ref waiting);
#pragma warning restore 420
                    }
                }
            }
        }
        catch (Exception x) { Trouble("I can't work out speech right now: " + x.Message); }
    }

    public static string Clean(string t) { return Regex.Replace(Regex.Replace(t, @"\[[^\]]*\]|\([^)]*\)|<[^>]*>", " "), @"\s+", " ").Trim(); }

    // What was said to Icarus, "" if only the name was said, or null if it wasn't addressed to Icarus.
    // Accepts likely misspellings (Ikarus, Icarius). "Kay" must not work: that is the user's brother.
    public static string ForJ(string t)
    {
        Match m = Regex.Match(t, @"^\W*(?:(?:hey|hi|hello|ok|okay|yo|um|uh|well|so|right|no|yeah)\W+){0,2}[ie][ck]+h?[ae]r+[iou]+s+\b(?!['\u2019])\W*(?<rest>.*)$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (!m.Success) return null;
        string r = m.Groups["rest"].Value.Trim();
        return r.Length == 0 ? "" : char.ToUpper(r[0]) + r.Substring(1);
    }

    // Noises rather than words.
    public static bool Filler(string t) { return Regex.IsMatch(t, @"^\W*((um+|uh+|hmm+|mm+|mhm|ah+|oh)\W*)*$", RegexOptions.IgnoreCase); }

    // Said while Icarus is talking, these mean "carry on", not "let me speak".
    public static bool Nod(string t) { return Regex.IsMatch(t, @"^\W*((yeah|yep|yes|ok|okay|right|uh huh|uh-huh|mhm|cool|nice|sure|wow|haha|ha)\W*){1,3}$", RegexOptions.IgnoreCase); }

    public static bool IsStop(string t)
    {
        return Regex.IsMatch(t, @"^\W*(?:(?:no|ok|okay|please|just|alright)\W+)*(?:stop|cancel|wait|hold on|hang on|enough|that's enough|never ?mind|be quiet|quiet|shush|shut up|stop talking|stop it)(?:\W+(?:please|that|it|now|a second|a sec|a minute))*\W*$", RegexOptions.IgnoreCase);
    }

    // Trailing off mid-thought: give the user longer to carry on.
    public static bool Unfinished(string t)
    {
        return !Regex.IsMatch(t, @"[.!?]\W*$") || Regex.IsMatch(t, @"\b(and|but|or|so|because|the|a|an|to|of|with|for|if|when|that|um|uh|like|my|your|is|then)\W*$", RegexOptions.IgnoreCase);
    }
}
