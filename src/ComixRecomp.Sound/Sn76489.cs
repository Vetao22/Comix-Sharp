namespace ComixRecomp.Sound;

/// <summary>Sega Mega Drive SN76489 PSG (3 square channels + 1 16-bit LFSR noise channel).</summary>
public sealed class Sn76489
{
    private static readonly int[] VolTable = new int[16];

    static Sn76489()
    {
        for (int i = 0; i < 15; i++)
            VolTable[i] = (int)Math.Round(2048.0 * Math.Pow(10.0, -i * 2.0 / 20.0));
        VolTable[15] = 0;
    }

    private readonly int[] _tone = new int[4];
    private readonly int[] _vol = new int[4];
    private readonly double[] _cnt = new double[4];
    private readonly int[] _pol = { 1, 1, 1, 1 };
    private ushort _lfsr = 0x8000;
    private int _latchedReg;

    public void Reset()
    {
        Array.Clear(_tone);
        for (int i = 0; i < 4; i++) { _vol[i] = 15; _cnt[i] = 1.0; _pol[i] = 1; }
        _lfsr = 0x8000;
        _latchedReg = 0;
    }

    public void Write(byte val)
    {
        if ((val & 0x80) != 0)
        {
            _latchedReg = (val >> 4) & 7;
            int ch = _latchedReg >> 1;
            if ((_latchedReg & 1) != 0) _vol[ch] = val & 15;
            else if (ch == 3) { _tone[3] = val & 7; _lfsr = 0x8000; }
            else _tone[ch] = (_tone[ch] & 0x3F0) | (val & 15);
        }
        else
        {
            int ch = _latchedReg >> 1;
            if ((_latchedReg & 1) != 0) _vol[ch] = val & 15;
            else if (ch == 3) { _tone[3] = val & 7; _lfsr = 0x8000; }
            else _tone[ch] = (_tone[ch] & 0xF) | ((val & 0x3F) << 4);
        }
    }

    /// <summary>Advances the PSG by one Z80/16 tick (~223,721.56 Hz).</summary>
    public int StepTick() => StepSample(1.0);

    /// <summary>Advances the PSG by multiple Z80/16 ticks in one fast pass.</summary>
    public int StepTicks(int ticks) => StepSample(ticks);

    /// <summary>
    /// Advances the PSG by an exact fractional number of Z80/16 ticks (e.g. 4.2 per YM2612 sample),
    /// box-integrating polarity over the interval to maintain exact pitch and suppress aliasing.
    /// </summary>
    public int StepSample(double ticks)
    {
        if (ticks <= 0.0) return 0;

        int sum = 0;
        for (int i = 0; i < 3; i++)
        {
            if (_tone[i] <= 1)
            {
                sum += VolTable[_vol[i]];
                continue;
            }

            double period = _tone[i];
            double c = _cnt[i];
            double rem = ticks;
            double acc = 0.0;
            while (rem > 0.0)
            {
                double dt = Math.Min(rem, c);
                acc += _pol[i] * dt;
                c -= dt;
                rem -= dt;
                if (c <= 1e-9)
                {
                    c += period;
                    _pol[i] = -_pol[i];
                }
            }
            _cnt[i] = c;
            sum += (int)Math.Round((acc / ticks) * VolTable[_vol[i]]);
        }

        int nf = _tone[3] & 3;
        double nPeriod = nf switch { 0 => 0x10, 1 => 0x20, 2 => 0x40, _ => Math.Max(1, _tone[2]) };
        bool white = (_tone[3] & 4) != 0;
        double nc = _cnt[3];
        double nRem = ticks;
        double nAcc = 0.0;
        while (nRem > 0.0)
        {
            double dt = Math.Min(nRem, nc);
            nAcc += ((_lfsr & 1) != 0 ? 1 : -1) * dt;
            nc -= dt;
            nRem -= dt;
            if (nc <= 1e-9)
            {
                nc += nPeriod;
                _pol[3] = -_pol[3];
                if (_pol[3] > 0)
                {
                    int bit = white ? (((_lfsr & 1) ^ ((_lfsr >> 3) & 1)) & 1) : (_lfsr & 1);
                    _lfsr = (ushort)((_lfsr >> 1) | (bit << 15));
                }
            }
        }
        _cnt[3] = nc;
        sum += (int)Math.Round((nAcc / ticks) * VolTable[_vol[3]]);
        return sum;
    }

    public void SaveState(BinaryWriter w)
    {
        for (int i = 0; i < 4; i++) { w.Write(_tone[i]); w.Write(_vol[i]); w.Write(_cnt[i]); w.Write(_pol[i]); }
        w.Write(_lfsr); w.Write(_latchedReg);
    }

    public void LoadState(BinaryReader r, int soundVersion = 3)
    {
        for (int i = 0; i < 4; i++)
        {
            _tone[i] = r.ReadInt32();
            _vol[i] = r.ReadInt32();
            _cnt[i] = soundVersion >= 3 ? r.ReadDouble() : r.ReadInt32();
            _pol[i] = r.ReadInt32();
        }
        _lfsr = r.ReadUInt16(); _latchedReg = r.ReadInt32();
    }
}
