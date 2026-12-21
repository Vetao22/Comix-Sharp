namespace ComixRecomp.Sound;

public static class SoundSelfTest
{
    public static List<(string Name, bool Pass, string Detail)> Run()
    {
        var results = new List<(string, bool, string)>();
        results.Add(TestZ80Loop());
        results.Add(TestZ80Neg());
        results.Add(TestYm440Hz());
        results.Add(TestYmDac());
        results.Add(TestPsg440Hz());
        results.Add(TestSampleRateAccuracy());
        results.Add(TestYmLfoPms());
        return results;
    }

    private static (string, bool, string) TestZ80Neg()
    {
        var rom = new byte[0x8000];
        var sys = new SoundSystem(rom, 48000);
        sys.WriteReset(true);
        sys.WriteBusRequest(true);
        // LD A, 5; NEG; LD (1000h), A; HALT
        byte[] prog = { 0x3E, 0x05, 0xED, 0x44, 0x32, 0x00, 0x10, 0x76 };
        Array.Copy(prog, sys.Z80Ram, prog.Length);
        sys.WriteBusRequest(false);
        sys.WriteReset(false);
        sys.RunCycles(200);
        byte val = sys.Z80Ram[0x1000];
        return ("Z80 NEG 5 -> 0xFB", val == 0xFB, $"expected 0xFB, got 0x{val:X2}");
    }

    private static (string, bool, string) TestZ80Loop()
    {
        // Sum 1..10 in A using DJNZ:
        //   3E 00   LD A,0
        //   06 0A   LD B,10
        // loop:
        //   80      ADD A,B
        //   10 FD   DJNZ loop
        //   32 00 10 LD (1000h),A
        //   76      HALT
        var rom = new byte[0x8000];
        var sys = new SoundSystem(rom, 48000);
        sys.WriteReset(true);
        sys.WriteBusRequest(true);
        byte[] prog = { 0x3E, 0x00, 0x06, 0x0A, 0x80, 0x10, 0xFD, 0x32, 0x00, 0x10, 0x76 };
        Array.Copy(prog, sys.Z80Ram, prog.Length);
        sys.WriteBusRequest(false);
        sys.WriteReset(false);
        sys.RunCycles(500);
        byte sum = sys.Z80Ram[0x1000];
        return ("Z80 sum loop 1..10", sum == 55, $"expected 55, got {sum}");
    }

    private static (string, bool, string) TestYm440Hz()
    {
        var rom = new byte[0x8000];
        var sys = new SoundSystem(rom, 48000);
        sys.Enhancements.Remastered = false;
        sys.Enhancements.MasterVolume = 1f;
        sys.WriteReset(false);
        sys.WriteBusRequest(true);

        void Ym(byte r, byte v) { sys.Write68k(0xA04000, r); sys.Write68k(0xA04001, v); }
        // Algo 7 (all 4 ops carriers), OP4 active only (TL=127 for OP1-3, TL=0 for OP4)
        Ym(0xB0, 0x07);
        Ym(0xB4, 0xC0); // L+R
        Ym(0x30, 0x01); Ym(0x34, 0x01); Ym(0x38, 0x01); Ym(0x3C, 0x01); // MUL=1
        Ym(0x40, 0x7F); Ym(0x44, 0x7F); Ym(0x48, 0x7F); Ym(0x4C, 0x10); // OP4 audible
        Ym(0x50, 0x1F); Ym(0x54, 0x1F); Ym(0x58, 0x1F); Ym(0x5C, 0x1F); // fast attack
        Ym(0x80, 0x0F); Ym(0x84, 0x0F); Ym(0x88, 0x0F); Ym(0x8C, 0x0F); // RR=15
        // Block=4, Fnum=1083 (~440.1 Hz at 53267 Hz)
        Ym(0xA4, (4 << 3) | (1083 >> 8));
        Ym(0xA0, 1083 & 0xFF);
        Ym(0x28, 0x80); // Key-on OP4 ch0

        var samples = new List<float>();
        var buf = new float[2048];
        for (int i = 0; i < 30; i++)
        {
            sys.RunCycles(59736); // 1 frame (~1/60s * 30 = 0.5s)
            int n = sys.ReadSamples(buf);
            for (int j = 0; j < n; j++) samples.Add(buf[j * 2]);
        }

        double sumSq = 0;
        int crossings = 0;
        for (int i = 1; i < samples.Count; i++)
        {
            sumSq += samples[i] * samples[i];
            if (samples[i - 1] <= 0 && samples[i] > 0) crossings++;
        }
        double rms = Math.Sqrt(sumSq / Math.Max(1, samples.Count));
        double durSec = samples.Count / 48000.0;
        double freq = crossings / Math.Max(0.001, durSec);
        bool ok = rms > 0.02 && Math.Abs(freq - 440.0) / 440.0 < 0.03;
        return ("YM2612 440 Hz tone", ok, $"RMS={rms:F4}, freq={freq:F1} Hz");
    }

    private static (string, bool, string) TestYmDac()
    {
        var rom = new byte[0x8000];
        var sys = new SoundSystem(rom, 48000);
        sys.Enhancements.Remastered = false;
        sys.Enhancements.MasterVolume = 1f;
        sys.WriteReset(false);
        sys.WriteBusRequest(true);
        sys.Write68k(0xA04002, 0xB6); sys.Write68k(0xA04003, 0xC0); // Ch6 L+R
        sys.Write68k(0xA04000, 0x2B); sys.Write68k(0xA04001, 0x80); // DAC enable
        sys.Write68k(0xA04000, 0x2A); sys.Write68k(0xA04001, 0xFF); // max positive
        sys.RunCycles(2000);
        var buf = new float[512];
        int n = sys.ReadSamples(buf);
        float maxPos = 0;
        for (int i = 0; i < n; i++) maxPos = Math.Max(maxPos, buf[i * 2]);

        sys.Write68k(0xA04000, 0x2A); sys.Write68k(0xA04001, 0x00); // max negative
        sys.RunCycles(2000);
        n = sys.ReadSamples(buf);
        float minNeg = 0;
        for (int i = 0; i < n; i++) minNeg = Math.Min(minNeg, buf[i * 2]);
        bool ok = maxPos > 0.05f && minNeg < -0.05f;
        return ("YM2612 Ch6 DAC", ok, $"maxPos={maxPos:F3}, minNeg={minNeg:F3}");
    }

    private static (string, bool, string) TestPsg440Hz()
    {
        var rom = new byte[0x8000];
        var sys = new SoundSystem(rom, 48000);
        sys.Enhancements.Remastered = false;
        sys.Enhancements.MasterVolume = 1f;
        sys.WriteReset(false);
        sys.WriteBusRequest(true);

        // SN76489 ch0 tone = 254 -> 3,579,545 / (32 * 254) ≈ 440.4 Hz
        const int tone = 254;
        sys.WritePsg((byte)(0x80 | (tone & 0x0F)));
        sys.WritePsg((byte)((tone >> 4) & 0x3F));
        sys.WritePsg(0x90); // ch0 full volume (attenuation 0)

        var samples = new List<float>();
        var buf = new float[2048];
        for (int i = 0; i < 30; i++)
        {
            sys.RunCycles(59736);
            int n = sys.ReadSamples(buf);
            for (int j = 0; j < n; j++) samples.Add(buf[j * 2]);
        }

        double sumSq = 0;
        int crossings = 0;
        for (int i = 1; i < samples.Count; i++)
        {
            sumSq += samples[i] * samples[i];
            if (samples[i - 1] <= 0 && samples[i] > 0) crossings++;
        }
        double rms = Math.Sqrt(sumSq / Math.Max(1, samples.Count));
        double durSec = samples.Count / 48000.0;
        double freq = crossings / Math.Max(0.001, durSec);
        bool ok = rms > 0.02 && Math.Abs(freq - 440.4) / 440.4 < 0.015;
        return ("SN76489 PSG 440 Hz tone", ok, $"RMS={rms:F4}, freq={freq:F1} Hz");
    }

    private static (string, bool, string) TestSampleRateAccuracy()
    {
        // Z80 executes a continuous tight 7-cycle loop (JR -2 = 12 cycles, LD A,0 = 7 cycles)
        // that used to overshoot on every RunCycles(182)/RunCycles(46) slice.
        var rom = new byte[0x8000];
        var sys = new SoundSystem(rom, 48000);
        sys.WriteReset(true);
        sys.WriteBusRequest(true);
        byte[] prog = { 0x3E, 0x00, 0x18, 0xFC }; // LD A,0; JR -4
        Array.Copy(prog, sys.Z80Ram, prog.Length);
        sys.WriteBusRequest(false);
        sys.WriteReset(false);

        var buf = new float[2048];
        int totalFrames = 0;
        for (int f = 0; f < 60; f++)
        {
            for (int line = 0; line < 262; line++)
            {
                sys.RunCycles(182);
                sys.RunCycles(46);
            }
            while (true)
            {
                int n = sys.ReadSamples(buf);
                if (n <= 0) break;
                totalFrames += n;
            }
        }
        double perFrame = totalFrames / 60.0;
        bool ok = Math.Abs(perFrame - 801.0) <= 8.0;
        return ("Z80/Audio sample-rate accuracy", ok, $"{perFrame:F2} samples/frame (target ~801.0)");
    }

    private static (string, bool, string) TestYmLfoPms()
    {
        var rom = new byte[0x8000];
        var sys = new SoundSystem(rom, 48000);
        sys.Enhancements.Remastered = false;
        sys.Enhancements.MasterVolume = 1f;
        sys.WriteReset(false);
        sys.WriteBusRequest(true);

        void Ym(byte r, byte v) { sys.Write68k(0xA04000, r); sys.Write68k(0xA04001, v); }
        Ym(0x22, 0x0F); // LFO enable, fastest freq (7)
        Ym(0xB0, 0x07);
        Ym(0xB4, 0xC7); // L+R, PMS=7 (max vibrato)
        Ym(0x30, 0x01); Ym(0x34, 0x01); Ym(0x38, 0x01); Ym(0x3C, 0x01);
        Ym(0x40, 0x7F); Ym(0x44, 0x7F); Ym(0x48, 0x7F); Ym(0x4C, 0x10);
        Ym(0x50, 0x1F); Ym(0x54, 0x1F); Ym(0x58, 0x1F); Ym(0x5C, 0x1F);
        Ym(0x80, 0x0F); Ym(0x84, 0x0F); Ym(0x88, 0x0F); Ym(0x8C, 0x0F);
        Ym(0xA4, (4 << 3) | (1083 >> 8));
        Ym(0xA0, 1083 & 0xFF);
        Ym(0x28, 0x80);

        var samples = new List<float>();
        var buf = new float[2048];
        for (int i = 0; i < 30; i++)
        {
            sys.RunCycles(59736);
            int n = sys.ReadSamples(buf);
            for (int j = 0; j < n; j++) samples.Add(buf[j * 2]);
        }

        // Measure min/max instantaneous period across zero crossings to confirm vibrato modulation
        var periods = new List<int>();
        int lastCross = -1;
        for (int i = 1; i < samples.Count; i++)
        {
            if (samples[i - 1] <= 0 && samples[i] > 0)
            {
                if (lastCross >= 0 && i - lastCross > 50 && i - lastCross < 200)
                    periods.Add(i - lastCross);
                lastCross = i;
            }
        }
        int minP = periods.Count > 0 ? periods.Min() : 0;
        int maxP = periods.Count > 0 ? periods.Max() : 0;
        int spread = maxP - minP;
        bool ok = periods.Count > 50 && spread >= 4 && spread <= 25;
        return ("YM2612 LFO PMS vibrato", ok, $"periods={periods.Count}, min={minP}, max={maxP}, spread={spread}");
    }
}
