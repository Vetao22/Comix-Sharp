using System.Runtime.CompilerServices;

namespace ComixRecomp.Sound;

/// <summary>
/// Yamaha YM2612 (OPN2) 6-channel 4-operator FM + Channel 6 8-bit DAC synthesizer.
/// Runs at native ~53,267 Hz sample rate.
/// </summary>
public sealed class Ym2612
{
    public const double NativeSampleRate = 53693175.0 / (7.0 * 144.0); // ~53267.04 Hz

    // Precomputed sine LUT (1024 entries, scaled to +-4096)
    private static readonly int[] SinTable = new int[1024];
    // Total level attenuation table: 0..2047 -> linear multiplier (Q12, 4096 = 1.0)
    private static readonly int[] AttenTable = new int[2048];
    // Detune table [dt & 3][keycode 0..31]
    private static readonly int[][] DetuneTable =
    {
        new[] { 0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0 },
        new[] { 0,0,0,0,1,1,1,1,1,1,1,1,2,2,2,2,2,3,3,3,4,4,4,5,5,6,6,7,8,8,8,8 },
        new[] { 1,1,1,1,2,2,2,2,2,3,3,3,4,4,4,5,5,6,6,7,8,8,9,10,11,12,13,14,16,16,16,16 },
        new[] { 2,2,2,2,2,3,3,3,4,4,4,5,5,6,6,7,8,8,9,10,11,12,13,15,16,17,19,20,22,22,22,22 },
    };
    private static readonly int[] LfoSteps = { 108, 77, 71, 67, 62, 44, 8, 5 };
    private static readonly int[] AmsShifts = { 8, 4, 2, 1 };

    // Authentic 16-row YM2612 hardware EG increment table covering rates 0..63
    private static readonly int[] EgStepShift = new int[64];
    private static readonly byte[,] EgInc =
    {
        {0,0,0,0,0,0,0,0}, {0,0,0,0,0,0,0,0},
        {0,1,0,1,0,1,0,1}, {0,1,1,1,0,1,0,1},
        {0,1,1,1,0,1,1,1}, {0,1,1,1,1,1,1,1},
        {1,1,1,1,1,1,1,1}, {1,1,1,2,1,1,1,2},
        {1,2,1,2,1,2,1,2}, {1,2,2,2,1,2,2,2},
        {2,2,2,2,2,2,2,2}, {2,2,2,4,2,2,2,4},
        {2,4,2,4,2,4,2,4}, {2,4,4,4,2,4,4,4},
        {4,4,4,4,4,4,4,4}, {8,8,8,8,8,8,8,8},
    };
    private static readonly int[] EgRateRow = new int[64];

    static Ym2612()
    {
        for (int i = 0; i < 1024; i++)
            SinTable[i] = (int)Math.Round(Math.Sin(i * (2.0 * Math.PI / 1024.0)) * 4096.0);

        for (int i = 0; i < 2048; i++)
        {
            double db = i * (96.0 / 1024.0);
            AttenTable[i] = i >= 1020 ? 0 : (int)Math.Round(Math.Pow(10.0, -db / 20.0) * 4096.0);
        }

        for (int r = 0; r < 64; r++)
        {
            if (r < 2) { EgStepShift[r] = 11; EgRateRow[r] = 0; }
            else if (r < 4) { EgStepShift[r] = 11; EgRateRow[r] = 2; }
            else if (r < 48) { EgStepShift[r] = 11 - ((r - 4) >> 2); EgRateRow[r] = 2 + (r & 3); }
            else if (r < 60) { EgStepShift[r] = 0; EgRateRow[r] = 6 + (r - 48) * 8 / 12; }
            else if (r < 62) { EgStepShift[r] = 0; EgRateRow[r] = 14; }
            else { EgStepShift[r] = 0; EgRateRow[r] = 15; }
        }
    }

    private enum EgState : byte { Off = 0, Attack = 1, Decay = 2, Sustain = 3, Release = 4 }

    private struct Operator
    {
        public uint Phase;
        public uint PhaseInc;
        public int EgLevel; // 0..1023 (0 = loudest, 1023 = silent)
        public EgState State;
        public bool KeyOn;
        public int Prev0, Prev1;
        public int Output;
        public int Dt, Mul, Tl, Ks, Ar, Dr, Sr, Rr, Sl, SsgEg;
        public bool Am;
    }

    private struct Channel
    {
        public int Fnum;
        public int Block;
        public int Algo;
        public int Fb;
        public bool Left, Right;
        public int Ams, Pms;
        public int KeyCode;
    }

    private readonly byte[,] _regs = new byte[2, 256];
    private readonly Channel[] _ch = new Channel[6];
    private readonly Operator[] _op = new Operator[24]; // flat: ch * 4 + op
    private readonly int[] _ch3Fnum = new int[4];
    private readonly int[] _ch3Block = new int[4];
    private readonly byte[] _fnumLatch = new byte[2];
    private byte _ch3FnumLatch;

    private int _addrLatch0, _addrLatch1;
    private byte _dacData;
    private bool _dacEnabled;
    private bool _ch3Special;

    private int _timerAVal, _timerBVal;
    private int _timerACnt, _timerBCnt;
    private int _timerBSub;
    private byte _timerCtrl;
    private byte _status;

    private bool _lfoEnable;
    private int _lfoFreq;
    private int _lfoCnt;
    private int _lfoPhase;
    private int _egClock;
    private int _egStep;

    public void Reset()
    {
        Array.Clear(_regs);
        Array.Clear(_ch);
        Array.Clear(_op);
        Array.Clear(_ch3Fnum);
        Array.Clear(_ch3Block);
        Array.Clear(_fnumLatch);
        _ch3FnumLatch = 0;
        for (int c = 0; c < 6; c++)
        {
            _ch[c].Left = _ch[c].Right = true;
            for (int o = 0; o < 4; o++)
            {
                _op[c * 4 + o].EgLevel = 1023;
                _op[c * 4 + o].State = EgState.Off;
            }
        }
        _addrLatch0 = _addrLatch1 = 0;
        _dacData = 0x80;
        _dacEnabled = false;
        _ch3Special = false;
        _timerAVal = _timerBVal = _timerACnt = _timerBCnt = _timerBSub = 0;
        _timerCtrl = _status = 0;
        _lfoEnable = false;
        _lfoFreq = _lfoCnt = _lfoPhase = 0;
        _egClock = _egStep = 0;
    }

    public byte ReadStatus() => _status;

    public void WritePort(int port, byte val)
    {
        int bank = (port >> 1) & 1;
        if ((port & 1) == 0)
        {
            if (bank == 0) _addrLatch0 = val;
            else _addrLatch1 = val;
            return;
        }

        int reg = bank == 0 ? _addrLatch0 : _addrLatch1;
        _regs[bank, reg] = val;

        if (bank == 0 && reg < 0x30)
        {
            WriteGlobalReg(reg, val);
            return;
        }

        if (reg >= 0x30 && reg < 0xA0)
        {
            int chOff = reg & 3;
            if (chOff == 3) return;
            int ch = bank * 3 + chOff;
            int opSlot = ((reg >> 2) & 3) switch { 0 => 0, 1 => 2, 2 => 1, _ => 3 };
            WriteOpReg(ch, opSlot, reg & 0xF0, val);
            return;
        }

        if (reg >= 0xA0 && reg <= 0xB6)
        {
            int chOff = reg & 3;
            if (chOff == 3) return;
            int ch = bank * 3 + chOff;
            WriteChReg(bank, ch, reg, val);
        }
    }

    private void WriteGlobalReg(int reg, byte val)
    {
        switch (reg)
        {
            case 0x22:
                _lfoEnable = (val & 8) != 0;
                _lfoFreq = val & 7;
                if (!_lfoEnable) _lfoPhase = 0;
                break;
            case 0x24:
                _timerAVal = (_timerAVal & 3) | (val << 2);
                break;
            case 0x25:
                _timerAVal = (_timerAVal & 0x3FC) | (val & 3);
                break;
            case 0x26:
                _timerBVal = val;
                break;
            case 0x27:
                _ch3Special = (val & 0xC0) != 0;
                if ((val & 0x10) != 0) _status &= 0xFE;
                if ((val & 0x20) != 0) _status &= 0xFD;
                if ((val & 1) != 0 && (_timerCtrl & 1) == 0) _timerACnt = _timerAVal;
                if ((val & 2) != 0 && (_timerCtrl & 2) == 0) { _timerBCnt = _timerBVal; _timerBSub = 0; }
                _timerCtrl = val;
                break;
            case 0x28:
                {
                    int ch = (val & 3) + ((val & 4) != 0 ? 3 : 0);
                    if ((val & 3) == 3) return;
                    for (int o = 0; o < 4; o++)
                        SetKey(ch, o, (val & (0x10 << o)) != 0);
                    break;
                }
            case 0x2A: _dacData = val; break;
            case 0x2B: _dacEnabled = (val & 0x80) != 0; break;
        }
    }

    private void SetKey(int ch, int o, bool on)
    {
        ref var op = ref _op[ch * 4 + o];
        if (op.KeyOn == on) return;
        op.KeyOn = on;
        if (on)
        {
            op.Phase = 0;
            op.State = EgState.Attack;
            int ar = EffectiveRate(op.Ar, op.Ks, _ch[ch].KeyCode);
            if (ar >= 62)
            {
                op.EgLevel = 0;
                op.State = op.Sl == 0 ? EgState.Sustain : EgState.Decay;
            }
        }
        else if (op.State != EgState.Off)
        {
            op.State = EgState.Release;
        }
    }

    private void WriteOpReg(int ch, int o, int group, byte val)
    {
        ref var op = ref _op[ch * 4 + o];
        switch (group)
        {
            case 0x30: op.Dt = (val >> 4) & 7; op.Mul = val & 15; UpdateOpPhase(ch, o); break;
            case 0x40: op.Tl = val & 0x7F; break;
            case 0x50: op.Ks = (val >> 6) & 3; op.Ar = val & 0x1F; break;
            case 0x60: op.Am = (val & 0x80) != 0; op.Dr = val & 0x1F; break;
            case 0x70: op.Sr = val & 0x1F; break;
            case 0x80: op.Sl = (val >> 4) & 15; op.Rr = val & 15; break;
            case 0x90: op.SsgEg = val & 15; break;
        }
    }

    private void WriteChReg(int bank, int ch, int reg, byte val)
    {
        int slot = reg & 0xFC;
        if (bank == 0 && (slot == 0xA8 || slot == 0xAC))
        {
            int idx = (reg & 3) switch { 1 => 0, 2 => 1, 0 => 2, _ => 3 };
            if (slot == 0xAC)
            {
                _ch3FnumLatch = val;
            }
            else
            {
                _ch3Block[idx] = (_ch3FnumLatch >> 3) & 7;
                _ch3Fnum[idx] = ((_ch3FnumLatch & 7) << 8) | val;
                if (_ch3Special) UpdateChPhase(2);
            }
            return;
        }

        if (slot == 0xA4)
        {
            _fnumLatch[bank] = val;
        }
        else if (slot == 0xA0)
        {
            byte hi = _fnumLatch[bank];
            _ch[ch].Block = (hi >> 3) & 7;
            _ch[ch].Fnum = ((hi & 7) << 8) | val;
            int f = _ch[ch].Fnum;
            int kc = _ch[ch].Block << 2;
            if ((f & 0x400) != 0) kc |= ((f & 0x380) != 0) ? 3 : 2;
            else if ((f & 0x380) == 0x380) kc |= 1;
            _ch[ch].KeyCode = kc;
            UpdateChPhase(ch);
        }
        else if (slot == 0xB0)
        {
            _ch[ch].Algo = val & 7;
            _ch[ch].Fb = (val >> 3) & 7;
        }
        else if (slot == 0xB4)
        {
            _ch[ch].Left = (val & 0x80) != 0;
            _ch[ch].Right = (val & 0x40) != 0;
            _ch[ch].Ams = (val >> 4) & 3;
            _ch[ch].Pms = val & 7;
        }
    }

    private void UpdateChPhase(int ch)
    {
        for (int o = 0; o < 4; o++) UpdateOpPhase(ch, o);
    }

    private void UpdateOpPhase(int ch, int o)
    {
        int fnum = _ch[ch].Fnum;
        int block = _ch[ch].Block;
        if (ch == 2 && _ch3Special && o < 3)
        {
            fnum = _ch3Fnum[o];
            block = _ch3Block[o];
        }
        int freq = (fnum << block) >> 1;
        int idx = ch * 4 + o;
        int dt = _op[idx].Dt;
        int dtVal = DetuneTable[dt & 3][_ch[ch].KeyCode & 31];
        if ((dt & 4) != 0) freq -= dtVal; else freq += dtVal;
        freq &= 0x1FFFF;
        int mul = _op[idx].Mul;
        uint inc = mul == 0 ? (uint)(freq >> 1) : (uint)(freq * mul);
        _op[idx].PhaseInc = inc & 0xFFFFF;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int EffectiveRate(int rate, int ks, int kc) =>
        rate == 0 ? 0 : Math.Min(63, rate * 2 + (kc >> (3 - ks)));

    public void StepSample(out int outLeft, out int outRight)
    {
        TickTimers();

        if (_lfoEnable && ++_lfoCnt >= LfoSteps[_lfoFreq])
        {
            _lfoCnt = 0;
            _lfoPhase = (_lfoPhase + 1) & 127;
        }

        _egClock++;
        bool tickEg = _egClock >= 3;
        if (tickEg) { _egClock = 0; _egStep++; }

        int l = 0, r = 0;
        for (int c = 0; c < 6; c++)
        {
            if (tickEg) StepChannelEg(c);
            int sample;
            if (c == 5 && _dacEnabled)
            {
                sample = ((int)_dacData - 128) << 5;
            }
            else
            {
                int b = c * 4;
                if (_op[b].State == EgState.Off && _op[b + 1].State == EgState.Off &&
                    _op[b + 2].State == EgState.Off && _op[b + 3].State == EgState.Off)
                    continue;
                sample = EvalChannel(c);
            }
            if (_ch[c].Left) l += sample;
            if (_ch[c].Right) r += sample;
        }
        outLeft = l;
        outRight = r;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void TickTimers()
    {
        if ((_timerCtrl & 1) != 0 && ++_timerACnt >= 1024)
        {
            _timerACnt = _timerAVal;
            if ((_timerCtrl & 4) != 0) _status |= 1;
        }
        if ((_timerCtrl & 2) != 0 && ++_timerBSub >= 16)
        {
            _timerBSub = 0;
            if (++_timerBCnt >= 256)
            {
                _timerBCnt = _timerBVal;
                if ((_timerCtrl & 8) != 0) _status |= 2;
            }
        }
    }

    private void StepChannelEg(int c)
    {
        int kc = _ch[c].KeyCode;
        int b = c * 4;
        for (int o = 0; o < 4; o++)
        {
            ref var op = ref _op[b + o];
            switch (op.State)
            {
                case EgState.Attack:
                    {
                        int rate = EffectiveRate(op.Ar, op.Ks, kc);
                        int shift = EgStepShift[rate];
                        if ((_egStep & ((1 << shift) - 1)) == 0)
                        {
                            int inc = EgInc[EgRateRow[rate], (_egStep >> shift) & 7];
                            if (inc > 0)
                            {
                                op.EgLevel += (~op.EgLevel * inc) >> 4;
                                if (op.EgLevel <= 0)
                                {
                                    op.EgLevel = 0;
                                    op.State = op.Sl == 0 ? EgState.Sustain : EgState.Decay;
                                }
                            }
                        }
                        break;
                    }
                case EgState.Decay:
                    {
                        int rate = EffectiveRate(op.Dr, op.Ks, kc);
                        int shift = EgStepShift[rate];
                        if (rate > 0 && (_egStep & ((1 << shift) - 1)) == 0)
                        {
                            int inc = EgInc[EgRateRow[rate], (_egStep >> shift) & 7];
                            op.EgLevel = Math.Min(1023, op.EgLevel + inc);
                            int sl = op.Sl == 15 ? 992 : op.Sl << 5;
                            if (op.EgLevel >= sl)
                            {
                                op.EgLevel = sl;
                                op.State = EgState.Sustain;
                            }
                        }
                        break;
                    }
                case EgState.Sustain:
                    {
                        int rate = EffectiveRate(op.Sr, op.Ks, kc);
                        int shift = EgStepShift[rate];
                        if (rate > 0 && (_egStep & ((1 << shift) - 1)) == 0)
                        {
                            int inc = EgInc[EgRateRow[rate], (_egStep >> shift) & 7];
                            op.EgLevel = Math.Min(1023, op.EgLevel + inc);
                            if (op.EgLevel >= 1023) op.State = EgState.Off;
                        }
                        break;
                    }
                case EgState.Release:
                    {
                        int rate = EffectiveRate(op.Rr * 2 + 1, op.Ks, kc);
                        int shift = EgStepShift[rate];
                        if ((_egStep & ((1 << shift) - 1)) == 0)
                        {
                            int inc = EgInc[EgRateRow[rate], (_egStep >> shift) & 7];
                            op.EgLevel = Math.Min(1023, op.EgLevel + inc);
                            if (op.EgLevel >= 1023) { op.EgLevel = 1023; op.State = EgState.Off; }
                        }
                        break;
                    }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int EvalOperator(int c, int o, int mod)
    {
        ref var op = ref _op[c * 4 + o];
        op.Phase = (op.Phase + op.PhaseInc) & 0xFFFFF;
        if (op.EgLevel >= 1020) { op.Output = 0; return 0; }

        int phase = (int)((op.Phase >> 10) + mod) & 1023;
        int atten = op.EgLevel + (op.Tl << 3);
        if (_lfoEnable && op.Am && _ch[c].Ams > 0)
        {
            int lfoTri = _lfoPhase < 64 ? _lfoPhase * 2 : (127 - _lfoPhase) * 2;
            atten += lfoTri >> AmsShifts[_ch[c].Ams];
        }
        int gain = AttenTable[Math.Min(2047, atten)];
        int val = (SinTable[phase] * gain) >> 12; // authentic +-4096 OPN2 range
        op.Output = val;
        return val;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int EvalChannel(int c)
    {
        ref var ch = ref _ch[c];
        ref var o0 = ref _op[c * 4];
        int fbMod = ch.Fb == 0 ? 0 : ((o0.Prev0 + o0.Prev1) >> (9 - ch.Fb));
        int s1 = EvalOperator(c, 0, fbMod);
        o0.Prev1 = o0.Prev0;
        o0.Prev0 = s1;

        int s2, s3, s4;
        switch (ch.Algo)
        {
            case 0:
                s2 = EvalOperator(c, 1, s1 >> 1);
                s3 = EvalOperator(c, 2, s2 >> 1);
                s4 = EvalOperator(c, 3, s3 >> 1);
                return s4;
            case 1:
                s2 = EvalOperator(c, 1, 0);
                s3 = EvalOperator(c, 2, (s1 + s2) >> 1);
                s4 = EvalOperator(c, 3, s3 >> 1);
                return s4;
            case 2:
                s2 = EvalOperator(c, 1, 0);
                s3 = EvalOperator(c, 2, s2 >> 1);
                s4 = EvalOperator(c, 3, (s1 + s3) >> 1);
                return s4;
            case 3:
                s2 = EvalOperator(c, 1, s1 >> 1);
                s3 = EvalOperator(c, 2, 0);
                s4 = EvalOperator(c, 3, (s2 + s3) >> 1);
                return s4;
            case 4:
                s2 = EvalOperator(c, 1, s1 >> 1);
                s3 = EvalOperator(c, 2, 0);
                s4 = EvalOperator(c, 3, s3 >> 1);
                return s2 + s4;
            case 5:
                s2 = EvalOperator(c, 1, s1 >> 1);
                s3 = EvalOperator(c, 2, s1 >> 1);
                s4 = EvalOperator(c, 3, s1 >> 1);
                return s2 + s3 + s4;
            case 6:
                s2 = EvalOperator(c, 1, s1 >> 1);
                s3 = EvalOperator(c, 2, 0);
                s4 = EvalOperator(c, 3, 0);
                return s2 + s3 + s4;
            default:
                s2 = EvalOperator(c, 1, 0);
                s3 = EvalOperator(c, 2, 0);
                s4 = EvalOperator(c, 3, 0);
                return s1 + s2 + s3 + s4;
        }
    }

    public void SaveState(BinaryWriter w)
    {
        for (int b = 0; b < 2; b++)
            for (int r = 0; r < 256; r++)
                w.Write(_regs[b, r]);
        w.Write(_addrLatch0); w.Write(_addrLatch1);
        w.Write(_fnumLatch[0]); w.Write(_fnumLatch[1]); w.Write(_ch3FnumLatch);
        w.Write(_dacData); w.Write(_dacEnabled); w.Write(_ch3Special);
        w.Write(_timerAVal); w.Write(_timerBVal); w.Write(_timerACnt); w.Write(_timerBCnt);
        w.Write(_timerBSub); w.Write(_timerCtrl); w.Write(_status);
        w.Write(_lfoEnable); w.Write(_lfoFreq); w.Write(_lfoCnt); w.Write(_lfoPhase);
        w.Write(_egClock); w.Write(_egStep);
        for (int i = 0; i < 4; i++) { w.Write(_ch3Fnum[i]); w.Write(_ch3Block[i]); }
        for (int c = 0; c < 6; c++)
        {
            w.Write(_ch[c].Fnum); w.Write(_ch[c].Block); w.Write(_ch[c].Algo); w.Write(_ch[c].Fb);
            w.Write(_ch[c].Left); w.Write(_ch[c].Right); w.Write(_ch[c].Ams); w.Write(_ch[c].Pms); w.Write(_ch[c].KeyCode);
            for (int o = 0; o < 4; o++)
            {
                ref var op = ref _op[c * 4 + o];
                w.Write(op.Phase); w.Write(op.PhaseInc); w.Write(op.EgLevel);
                w.Write((byte)op.State); w.Write(op.KeyOn);
                w.Write(op.Prev0); w.Write(op.Prev1); w.Write(op.Output);
                w.Write(op.Dt); w.Write(op.Mul); w.Write(op.Tl); w.Write(op.Ks);
                w.Write(op.Ar); w.Write(op.Dr); w.Write(op.Sr); w.Write(op.Rr);
                w.Write(op.Sl); w.Write(op.SsgEg); w.Write(op.Am);
            }
        }
    }

    public void LoadState(BinaryReader r)
    {
        for (int b = 0; b < 2; b++)
            for (int reg = 0; reg < 256; reg++)
                _regs[b, reg] = r.ReadByte();
        _addrLatch0 = r.ReadInt32(); _addrLatch1 = r.ReadInt32();
        _fnumLatch[0] = r.ReadByte(); _fnumLatch[1] = r.ReadByte(); _ch3FnumLatch = r.ReadByte();
        _dacData = r.ReadByte(); _dacEnabled = r.ReadBoolean(); _ch3Special = r.ReadBoolean();
        _timerAVal = r.ReadInt32(); _timerBVal = r.ReadInt32(); _timerACnt = r.ReadInt32(); _timerBCnt = r.ReadInt32();
        _timerBSub = r.ReadInt32(); _timerCtrl = r.ReadByte(); _status = r.ReadByte();
        _lfoEnable = r.ReadBoolean(); _lfoFreq = r.ReadInt32(); _lfoCnt = r.ReadInt32(); _lfoPhase = r.ReadInt32();
        _egClock = r.ReadInt32(); _egStep = r.ReadInt32();
        for (int i = 0; i < 4; i++) { _ch3Fnum[i] = r.ReadInt32(); _ch3Block[i] = r.ReadInt32(); }
        for (int c = 0; c < 6; c++)
        {
            _ch[c].Fnum = r.ReadInt32(); _ch[c].Block = r.ReadInt32(); _ch[c].Algo = r.ReadInt32(); _ch[c].Fb = r.ReadInt32();
            _ch[c].Left = r.ReadBoolean(); _ch[c].Right = r.ReadBoolean(); _ch[c].Ams = r.ReadInt32(); _ch[c].Pms = r.ReadInt32(); _ch[c].KeyCode = r.ReadInt32();
            for (int o = 0; o < 4; o++)
            {
                ref var op = ref _op[c * 4 + o];
                op.Phase = r.ReadUInt32(); op.PhaseInc = r.ReadUInt32(); op.EgLevel = r.ReadInt32();
                op.State = (EgState)r.ReadByte(); op.KeyOn = r.ReadBoolean();
                op.Prev0 = r.ReadInt32(); op.Prev1 = r.ReadInt32(); op.Output = r.ReadInt32();
                op.Dt = r.ReadInt32(); op.Mul = r.ReadInt32(); op.Tl = r.ReadInt32(); op.Ks = r.ReadInt32();
                op.Ar = r.ReadInt32(); op.Dr = r.ReadInt32(); op.Sr = r.ReadInt32(); op.Rr = r.ReadInt32();
                op.Sl = r.ReadInt32(); op.SsgEg = r.ReadInt32(); op.Am = r.ReadBoolean();
            }
        }
    }
}
