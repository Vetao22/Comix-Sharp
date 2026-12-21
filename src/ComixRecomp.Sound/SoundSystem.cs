namespace ComixRecomp.Sound;

/// <summary>
/// Coordinates the primary BGM Z80/YM2612/SN76489 engine and an optional lockstep
/// secondary SFX Z80/YM2612/SN76489 engine with GEMS FIFO command routing so sound
/// effects never steal channels from the background music.
/// </summary>
public sealed class SoundSystem : IZ80Bus
{
    public const double MasterClock = 53693175.0;
    public const double Z80Clock = MasterClock / 15.0; // 3,579,545 Hz
    public const int Z80CyclesPerYmSample = 67; // ~3,579,545 / 53,267.04 ≈ 67.20
    private const int RingCapacity = 32768; // stereo floats (must be power of 2)
    private const int RingMask = RingCapacity - 1;
    private const int GemsFifoBase = 0x1B40;
    private const int GemsFifoSize = 64;
    private const int GemsWritePtrAddr = 0x0036;

    private sealed class SfxZ80Bus : IZ80Bus
    {
        private readonly SoundSystem _owner;
        public SfxZ80Bus(SoundSystem owner) => _owner = owner;

        public byte Read(ushort addr)
        {
            if (addr < 0x4000) return _owner._sfxZ80Ram[addr & 0x1FFF];
            if (addr < 0x6000) return _owner._sfxYm.ReadStatus();
            if (addr < 0x8000) return 0xFF;
            uint romAddr = (_owner._sfxBank << 15) | (uint)(addr & 0x7FFF);
            return romAddr < _owner._rom68k.Length ? _owner._rom68k[romAddr & _owner._romMask] : (byte)0xFF;
        }

        public void Write(ushort addr, byte val)
        {
            if (addr < 0x4000) { _owner._sfxZ80Ram[addr & 0x1FFF] = val; return; }
            if (addr < 0x6000) { _owner._sfxYm.WritePort(addr & 3, val); return; }
            if (addr >= 0x6000 && addr < 0x6100) { _owner._sfxBank = (_owner._sfxBank >> 1) | ((uint)(val & 1) << 8); return; }
            if (addr >= 0x7F00 && addr <= 0x7FFF && (addr & 0x1F) == 0x11) { _owner._sfxPsg.Write(val); }
        }

        public byte In(ushort port) => 0xFF;
        public void Out(ushort port, byte val) { }
    }

    private readonly byte[] _rom68k;
    private readonly uint _romMask;

    // Primary (BGM) sound engine
    private readonly Z80 _z80;
    private readonly Ym2612 _ym = new();
    private readonly Sn76489 _psg = new();
    private uint _bank;       // 9-bit bank register (bits 15..23 of 68k addr)
    private int _cycleDebt;
    private int _psgLatch;

    // Secondary (dedicated SFX) sound engine
    private readonly byte[] _sfxZ80Ram = new byte[0x2000];
    private readonly Z80 _sfxZ80;
    private readonly Ym2612 _sfxYm = new();
    private readonly Sn76489 _sfxPsg = new();
    private uint _sfxBank;
    private int _sfxCycleDebt;
    private int _sfxPsgLatch;

    // GEMS 68k->Z80 FIFO router state
    private readonly byte[] _vFifo = new byte[GemsFifoSize];
    private byte _vWritePtr;
    private bool _vFifoUsed;
    private bool _gemsActive;
    private int _seqBase = -1;
    private readonly byte[] _cmdBuf = new byte[16];
    private int _cmdLen;
    private int _cmdExpected;

    private readonly Resampler _resampler;
    private readonly Enhancer _enhancer;

    private readonly float[] _ring = new float[RingCapacity];
    private int _ringWrite, _ringRead, _ringCount;

    private bool _z80Reset = true;
    private bool _busReq;
    private double _ymAcc;

    public byte[] Z80Ram { get; } = new byte[0x2000];
    public SoundEnhancements Enhancements { get; } = new();
    public bool BusGranted => _busReq;
    public int AvailableSamples => _ringCount / 2;
    public int RoutedBgmCommands { get; private set; }
    public int RoutedSfxCommands { get; private set; }

    public SoundSystem(byte[] rom68k, int outputRate = 48000)
    {
        _rom68k = rom68k;
        _romMask = (uint)Math.Max(0, rom68k.Length - 1);
        _z80 = new Z80(this);
        _sfxZ80 = new Z80(new SfxZ80Bus(this));
        _resampler = new Resampler(Ym2612.NativeSampleRate, outputRate);
        _enhancer = new Enhancer(outputRate);
        Reset();
    }

    public void Reset()
    {
        Array.Clear(Z80Ram);
        Array.Clear(_sfxZ80Ram);
        Array.Clear(_vFifo);
        Array.Clear(_cmdBuf);
        _z80.Reset();
        _ym.Reset();
        _psg.Reset();
        _sfxZ80.Reset();
        _sfxYm.Reset();
        _sfxPsg.Reset();
        _resampler.Reset();
        _enhancer.Reset();
        _bank = 0;
        _sfxBank = 0;
        _z80Reset = true;
        _busReq = false;
        _ymAcc = 0;
        _psgLatch = 0;
        _sfxPsgLatch = 0;
        _cycleDebt = 0;
        _sfxCycleDebt = 0;
        _vWritePtr = 0;
        _vFifoUsed = false;
        _gemsActive = false;
        _seqBase = -1;
        _cmdLen = 0;
        _cmdExpected = 0;
        RoutedBgmCommands = 0;
        RoutedSfxCommands = 0;
        _ringWrite = _ringRead = _ringCount = 0;
    }

    // ---- 68k interface -------------------------------------------------------------------------
    public void WriteBusRequest(bool request) => _busReq = request;

    public void WriteReset(bool resetAsserted)
    {
        if (resetAsserted && !_z80Reset)
        {
            _z80.Reset();
            _ym.Reset();
            _bank = 0;
            _sfxZ80.Reset();
            _sfxYm.Reset();
            _sfxBank = 0;
            _sfxCycleDebt = 0;
            _vWritePtr = 0;
            _vFifoUsed = false;
            _gemsActive = false;
            _seqBase = -1;
            _cmdLen = 0;
            _cmdExpected = 0;
        }
        else if (!resetAsserted && _z80Reset)
        {
            _z80.Reset();
            _sfxZ80.Reset();
            _vWritePtr = 0;
            _vFifoUsed = false;
            _gemsActive = false;
            _cmdLen = 0;
            _cmdExpected = 0;
        }
        _z80Reset = resetAsserted;
    }

    public byte Read68k(uint address)
    {
        if (!_busReq) return 0xFF;
        ushort za = (ushort)(address & 0xFFFF);
        if (za == GemsWritePtrAddr && (_gemsActive || _vFifoUsed)) return _vWritePtr;
        if (za < 0x4000) return Z80Ram[za & 0x1FFF];
        if (za < 0x6000) return _ym.ReadStatus();
        return 0xFF;
    }

    public void Write68k(uint address, byte value)
    {
        if (!_busReq) return;
        ushort za = (ushort)(address & 0xFFFF);
        if (za < 0x4000)
        {
            int ramAddr = za & 0x1FFF;
            if (_z80Reset)
            {
                Z80Ram[ramAddr] = value;
                _sfxZ80Ram[ramAddr] = value;
                return;
            }

            if (ramAddr >= GemsFifoBase && ramAddr < GemsFifoBase + GemsFifoSize)
            {
                _vFifo[ramAddr - GemsFifoBase] = value;
                if (!_gemsActive && !_vFifoUsed)
                {
                    Z80Ram[ramAddr] = value;
                    _sfxZ80Ram[ramAddr] = value;
                }
                return;
            }

            if (ramAddr == GemsWritePtrAddr)
            {
                CommitGemsFifo(value);
                return;
            }

            Z80Ram[ramAddr] = value;
            if (!_gemsActive)
                _sfxZ80Ram[ramAddr] = value;
            return;
        }
        if (za < 0x6000) { _ym.WritePort(za & 3, value); return; }
        if (za == 0x6000) { _bank = (_bank >> 1) | ((uint)(value & 1) << 8); return; }
        if (za >= 0x7F00 && za <= 0x7FFF && (za & 0x1F) == 0x11) { _psg.Write(value); }
    }

    public void WritePsg(byte value) => _psg.Write(value);

    public void SetZ80Interrupt(bool asserted)
    {
        _z80.SetInt(asserted);
        _sfxZ80.SetInt(asserted);
    }

    // ---- GEMS FIFO Command Router --------------------------------------------------------------
    private void CommitGemsFifo(byte newWritePtr)
    {
        byte nextPtr = (byte)(newWritePtr & (GemsFifoSize - 1));
        if (!_vFifoUsed)
        {
            // First live FIFO commit after reset: preserve any pre-committed offset
            _vFifoUsed = true;
            _vWritePtr = (byte)(Z80Ram[GemsWritePtrAddr] & (GemsFifoSize - 1));
        }

        int guard = 0;
        while (_vWritePtr != nextPtr && guard++ < GemsFifoSize)
        {
            byte b = _vFifo[_vWritePtr];
            _vWritePtr = (byte)((_vWritePtr + 1) & (GemsFifoSize - 1));
            FeedGemsByte(b);
        }
    }

    private void FeedGemsByte(byte b)
    {
        if (_cmdLen == 0)
        {
            if (b == 0xFF)
            {
                _cmdBuf[0] = 0xFF;
                _cmdLen = 1;
                _cmdExpected = 0;
            }
            else
            {
                PushByteToBoth(b);
            }
            return;
        }

        _cmdBuf[_cmdLen++] = b;
        if (_cmdLen == 2)
        {
            if (b == 0x0B)
            {
                _cmdExpected = 14; // FF 0B + 4x3-byte bank pointers
            }
            else if (b == 0x10 || b == 0x12)
            {
                _cmdExpected = 3;  // FF 10 <seq> / FF 12 <seq>
            }
            else
            {
                PushSpanToBoth(_cmdBuf.AsSpan(0, 2));
                _cmdLen = 0;
                _cmdExpected = 0;
            }
            return;
        }

        if (_cmdLen >= _cmdExpected)
        {
            DispatchGemsCommand(_cmdBuf.AsSpan(0, _cmdLen));
            _cmdLen = 0;
            _cmdExpected = 0;
        }
    }

    private void DispatchGemsCommand(ReadOnlySpan<byte> cmd)
    {
        byte op = cmd[1];
        if (op == 0x0B && cmd.Length == 14)
        {
            // Bank layout: patch[2..4], env[5..7], seq[8..10], samp[11..13] (24-bit LE)
            _seqBase = cmd[8] | (cmd[9] << 8) | (cmd[10] << 16);
            _gemsActive = true;
            PushSpanToBoth(cmd);
            return;
        }

        if ((op == 0x10 || op == 0x12) && cmd.Length == 3)
        {
            byte seq = cmd[2];
            if (op == 0x12 && (seq == 0xFF || !_gemsActive))
            {
                PushSpanToBoth(cmd);
                return;
            }

            if (_gemsActive && Enhancements.SeparateSfxChannels)
            {
                int chCount = GetSequenceChannelCount(seq);
                if (chCount is >= 1 and <= 3)
                {
                    PushToFifo(_sfxZ80Ram, cmd);
                    if (op == 0x10) RoutedSfxCommands++;
                    return;
                }
            }

            PushToFifo(Z80Ram, cmd);
            if (op == 0x10) RoutedBgmCommands++;
            return;
        }

        PushSpanToBoth(cmd);
    }

    private int GetSequenceChannelCount(byte seq)
    {
        if (_seqBase < 0 || _seqBase + seq * 2 + 1 >= _rom68k.Length) return 0;
        int off = _rom68k[_seqBase + seq * 2] | (_rom68k[_seqBase + seq * 2 + 1] << 8);
        int addr = _seqBase + off;
        if (addr < 0 || addr >= _rom68k.Length) return 0;
        return _rom68k[addr];
    }

    private void PushByteToBoth(byte b)
    {
        Span<byte> one = stackalloc byte[1] { b };
        PushSpanToBoth(one);
    }

    private void PushSpanToBoth(ReadOnlySpan<byte> bytes)
    {
        PushToFifo(Z80Ram, bytes);
        PushToFifo(_sfxZ80Ram, bytes);
    }

    private static void PushToFifo(byte[] z80Ram, ReadOnlySpan<byte> bytes)
    {
        int w = z80Ram[GemsWritePtrAddr] & (GemsFifoSize - 1);
        for (int i = 0; i < bytes.Length; i++)
        {
            z80Ram[GemsFifoBase + w] = bytes[i];
            w = (w + 1) & (GemsFifoSize - 1);
        }
        z80Ram[GemsWritePtrAddr] = (byte)w;
    }

    // ---- Z80 bus (BGM engine) ------------------------------------------------------------------
    byte IZ80Bus.Read(ushort addr)
    {
        if (addr < 0x4000) return Z80Ram[addr & 0x1FFF];
        if (addr < 0x6000) return _ym.ReadStatus();
        if (addr < 0x8000) return 0xFF;
        uint romAddr = (_bank << 15) | (uint)(addr & 0x7FFF);
        return romAddr < _rom68k.Length ? _rom68k[romAddr & _romMask] : (byte)0xFF;
    }

    void IZ80Bus.Write(ushort addr, byte val)
    {
        if (addr < 0x4000) { Z80Ram[addr & 0x1FFF] = val; return; }
        if (addr < 0x6000) { _ym.WritePort(addr & 3, val); return; }
        if (addr >= 0x6000 && addr < 0x6100) { _bank = (_bank >> 1) | ((uint)(val & 1) << 8); return; }
        if (addr >= 0x7F00 && addr <= 0x7FFF && (addr & 0x1F) == 0x11) { _psg.Write(val); }
    }

    byte IZ80Bus.In(ushort port) => 0xFF;
    void IZ80Bus.Out(ushort port, byte val) { }

    // ---- Emulation step ------------------------------------------------------------------------
    private const double Z80PerYm = Z80Clock / Ym2612.NativeSampleRate; // 67.2 exact
    private const double PsgTicksPerYm = Z80PerYm / 16.0;               // 4.2 exact

    public void RunCycles(int z80Cycles)
    {
        _cycleDebt += z80Cycles;
        while (_cycleDebt > 0)
        {
            int step = (!_z80Reset && !_busReq) ? _z80.Step() : Math.Min(_cycleDebt, 16);
            _cycleDebt -= step;

            bool runSfx = _gemsActive && Enhancements.SeparateSfxChannels && !_z80Reset && !_busReq;
            if (runSfx)
            {
                _sfxCycleDebt += step;
                while (_sfxCycleDebt > 0)
                    _sfxCycleDebt -= _sfxZ80.Step();
            }

            _ymAcc += step;
            while (_ymAcc >= Z80PerYm)
            {
                _ymAcc -= Z80PerYm;
                _psgLatch = _psg.StepSample(PsgTicksPerYm);
                _ym.StepSample(out int fmL, out int fmR);
                int psgSum = _psgLatch;

                if (_gemsActive && Enhancements.SeparateSfxChannels)
                {
                    _sfxPsgLatch = _sfxPsg.StepSample(PsgTicksPerYm);
                    _sfxYm.StepSample(out int sfxL, out int sfxR);
                    fmL += sfxL;
                    fmR += sfxR;
                    psgSum += _sfxPsgLatch;
                }

                float fl = (fmL * Enhancements.FmVolume + psgSum * Enhancements.PsgVolume) / 14336f;
                float fr = (fmR * Enhancements.FmVolume + psgSum * Enhancements.PsgVolume) / 14336f;
                _resampler.PushNativeSample(fl, fr, Enhancements.Remastered, _ring, ref _ringWrite, RingMask, ref _ringCount);
            }
        }
    }

    /// <summary>Drops oldest buffered samples if queued audio exceeds maxFrames.</summary>
    public void TrimBuffer(int maxFrames)
    {
        int avail = _ringCount / 2;
        if (avail <= maxFrames) return;
        int drop = (avail - maxFrames) * 2;
        _ringRead = (_ringRead + drop) & RingMask;
        _ringCount -= drop;
    }

    public int ReadSamples(Span<float> interleavedStereo)
    {
        int availFrames = _ringCount / 2;
        int wantFrames = Math.Min(availFrames, interleavedStereo.Length / 2);
        for (int i = 0; i < wantFrames; i++)
        {
            float l = _ring[_ringRead & RingMask];
            float r = _ring[(_ringRead + 1) & RingMask];
            _ringRead = (_ringRead + 2) & RingMask;
            _ringCount -= 2;
            _enhancer.ProcessSample(ref l, ref r, Enhancements);
            interleavedStereo[i * 2] = l;
            interleavedStereo[i * 2 + 1] = r;
        }
        return wantFrames;
    }

    public void SaveState(BinaryWriter w)
    {
        w.Write(5); // version (5: dual-GEMS dedicated SFX engine)
        w.Write(_bank);
        w.Write(_z80Reset);
        w.Write(_busReq);
        w.Write(_ymAcc);
        w.Write(_psgLatch);
        w.Write(_cycleDebt);
        w.Write(Z80Ram);
        _z80.SaveState(w);
        _ym.SaveState(w);
        _psg.SaveState(w);

        w.Write(_gemsActive);
        w.Write(_vFifoUsed);
        w.Write(_vWritePtr);
        w.Write(_seqBase);
        w.Write(_vFifo);
        w.Write(_cmdLen);
        w.Write(_cmdExpected);
        w.Write(_cmdBuf);
        w.Write(_sfxBank);
        w.Write(_sfxCycleDebt);
        w.Write(_sfxPsgLatch);
        w.Write(_sfxZ80Ram);
        _sfxZ80.SaveState(w);
        _sfxYm.SaveState(w);
        _sfxPsg.SaveState(w);
    }

    public void LoadState(BinaryReader r)
    {
        int ver = r.ReadInt32();
        if (ver < 2 || ver > 5) throw new InvalidDataException($"Unsupported sound state version {ver}");
        _bank = r.ReadUInt32();
        _z80Reset = r.ReadBoolean();
        _busReq = r.ReadBoolean();
        _ymAcc = r.ReadDouble();
        _psgLatch = r.ReadInt32();
        _cycleDebt = ver >= 4 ? r.ReadInt32() : 0;
        r.Read(Z80Ram, 0, Z80Ram.Length);
        _z80.LoadState(r);
        _ym.LoadState(r);
        _psg.LoadState(r, ver);

        if (ver >= 5)
        {
            _gemsActive = r.ReadBoolean();
            _vFifoUsed = r.ReadBoolean();
            _vWritePtr = r.ReadByte();
            _seqBase = r.ReadInt32();
            r.Read(_vFifo, 0, _vFifo.Length);
            _cmdLen = r.ReadInt32();
            _cmdExpected = r.ReadInt32();
            r.Read(_cmdBuf, 0, _cmdBuf.Length);
            _sfxBank = r.ReadUInt32();
            _sfxCycleDebt = r.ReadInt32();
            _sfxPsgLatch = r.ReadInt32();
            r.Read(_sfxZ80Ram, 0, _sfxZ80Ram.Length);
            _sfxZ80.LoadState(r);
            _sfxYm.LoadState(r);
            _sfxPsg.LoadState(r, ver);
        }
        else
        {
            _gemsActive = false;
            _vFifoUsed = false;
            _vWritePtr = 0;
            _seqBase = -1;
            Array.Clear(_vFifo);
            _cmdLen = 0;
            _cmdExpected = 0;
            Array.Clear(_cmdBuf);
            _sfxBank = 0;
            _sfxCycleDebt = 0;
            _sfxPsgLatch = 0;
            Array.Clear(_sfxZ80Ram);
            _sfxZ80.Reset();
            _sfxYm.Reset();
            _sfxPsg.Reset();
        }

        _resampler.Reset();
        _enhancer.Reset();
        _ringWrite = _ringRead = _ringCount = 0;
    }
}
