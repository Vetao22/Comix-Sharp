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
    private readonly int[] _cnt = new int[4];
    private readonly int[] _pol = { 1, 1, 1, 1 };
    private ushort _lfsr = 0x8000;
    private int _latchedReg;

    public void Reset()
    {
        Array.Clear(_tone);
        for (int i = 0; i < 4; i++) { _vol[i] = 15; _cnt[i] = 1; _pol[i] = 1; }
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

    /// <summary>Advances the PSG by one Z80/16 tick (~223,721 Hz).</summary>
    public int StepTick() => StepTicks(1);

    /// <summary>Advances the PSG by multiple Z80/16 ticks in one fast pass.</summary>
    public int StepTicks(int ticks)
    {
        int sum = 0;
        for (int i = 0; i < 3; i++)
        {
            int c = _cnt[i] - ticks;
            if (c <= 0)
            {
                int period = _tone[i] <= 0 ? 1 : _tone[i];
                while (c <= 0)
                {
                    c += period;
                    _pol[i] = -_pol[i];
                }
            }
            _cnt[i] = c;
            sum += _pol[i] * VolTable[_vol[i]];
        }

        int nc = _cnt[3] - ticks;
        if (nc <= 0)
        {
            int nf = _tone[3] & 3;
            int period = nf switch { 0 => 0x10, 1 => 0x20, 2 => 0x40, _ => Math.Max(1, _tone[2]) };
            bool white = (_tone[3] & 4) != 0;
            while (nc <= 0)
            {
                nc += period;
                _pol[3] = -_pol[3];
                if (_pol[3] > 0)
                {
                    int bit = white ? (((_lfsr & 1) ^ ((_lfsr >> 3) & 1)) & 1) : (_lfsr & 1);
                    _lfsr = (ushort)((_lfsr >> 1) | (bit << 15));
                }
            }
        }
        _cnt[3] = nc;
        sum += ((_lfsr & 1) != 0 ? 1 : -1) * VolTable[_vol[3]];
        return sum;
    }

    public void SaveState(BinaryWriter w)
    {
        for (int i = 0; i < 4; i++) { w.Write(_tone[i]); w.Write(_vol[i]); w.Write(_cnt[i]); w.Write(_pol[i]); }
        w.Write(_lfsr); w.Write(_latchedReg);
    }

    public void LoadState(BinaryReader r)
    {
        for (int i = 0; i < 4; i++) { _tone[i] = r.ReadInt32(); _vol[i] = r.ReadInt32(); _cnt[i] = r.ReadInt32(); _pol[i] = r.ReadInt32(); }
        _lfsr = r.ReadUInt16(); _latchedReg = r.ReadInt32();
    }
}
